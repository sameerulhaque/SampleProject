using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class SupportResistance
    {
        // Main: detect horizontal levels by clustering pivot prices with adaptive tolerance.
        // Resistance: pivot highs from Close
        // Support: pivot lows from Low
        public static (List<LevelPoint> supports, List<LevelPoint> resistances) GetLevels(
            IReadOnlyList<EodPoint> data,
            int window = 500,
            int pivotLR = 3,
            int minTouches = 2)
        {
            if (data == null || data.Count < 30)
                return (new(), new());

            int start = Math.Max(0, data.Count - window);
            var slice = data.Skip(start).ToList();

            var close = slice.Select(x => x.Close).ToArray();
            var low = slice.Select(x => x.Low).ToArray();
            var vol = slice.Select(x => x.Volume).ToArray();

            DateTimeOffset lastDate = slice[^1].Date;

            // volatility proxy (no High available)
            double volPct = slice
                .Select(x => x.Close > 0 ? (x.Close - x.Low) / x.Close : 0)
                .Where(x => x > 0)
                .DefaultIfEmpty(0.015)
                .Average();

            double tolPct = Math.Clamp(volPct * 100 * 1.8, 0.8, 3.0);

            // -------- attempt 1 (strict pivots) --------
            var (s1, r1) = BuildLevels(slice, close, low, vol, lastDate, pivotLR, tolPct, minTouches);
            if (s1.Count > 0 || r1.Count > 0)
                return EnsureMinimumLevels(slice, s1, r1);

            // -------- attempt 2 (relaxed) --------
            var (s2, r2) = BuildLevels(slice, close, low, vol, lastDate,
                                      pivotLR: Math.Max(1, pivotLR - 1),
                                      tolPct: tolPct * 1.3,
                                      minTouches: 1);

            if (s2.Count > 0 || r2.Count > 0)
                return EnsureMinimumLevels(slice, s2, r2);

            // -------- fallback (guaranteed) --------
            return FallbackLevels(slice);
        }
        private static (List<LevelPoint> supports, List<LevelPoint> resistances) BuildLevels(
    List<EodPoint> slice,
    double[] close,
    double[] low,
    double[] vol,
    DateTimeOffset lastDate,
    int pivotLR,
    double tolPct,
    int minTouches)
        {
            var pivH = Indicators.PivotHighs(close, pivotLR);
            var pivL = Indicators.PivotLows(low, pivotLR);

            var resistanceCandidates = pivH.Select(i =>
                new Candidate(close[i], vol[i], slice[i].Date)
            ).ToList();

            var supportCandidates = pivL.Select(i =>
                new Candidate(low[i], vol[i], slice[i].Date)
            ).ToList();

            var resistances = Cluster(resistanceCandidates, tolPct, minTouches, lastDate);
            var supports = Cluster(supportCandidates, tolPct, minTouches, lastDate);

            return (supports, resistances);
        }
        private static (List<LevelPoint> supports, List<LevelPoint> resistances) EnsureMinimumLevels(
       List<EodPoint> slice,
       List<LevelPoint> supports,
       List<LevelPoint> resistances)
        {
            double lastClose = slice[^1].Close;
            var lastTouch = slice[^1].Date;

            // Sort (support below price, resistance above price)
            supports = (supports ?? new List<LevelPoint>())
                .Where(x => x.Price > 0 && x.Price < lastClose * 0.999)   // keep meaningful supports
                .OrderByDescending(x => x.Price)
                .ToList();

            resistances = (resistances ?? new List<LevelPoint>())
                .Where(x => x.Price > lastClose * 1.001)                  // keep meaningful resistances
                .OrderBy(x => x.Price)
                .ToList();

            // If supports empty: derive from rolling lows
            if (supports.Count == 0)
            {
                var s = new List<double>
        {
            SafeMinLow(slice, 20),
            SafeMinLow(slice, 60),
            SafeMinLow(slice, 120)
        }
                .Where(x => x > 0 && x < lastClose)
                .Distinct()
                .OrderByDescending(x => x)
                .Take(4)
                .ToList();

                // If still nothing (e.g., bad data), force 2 levels near price
                if (s.Count == 0)
                {
                    s.Add(lastClose * 0.98);
                    s.Add(lastClose * 0.95);
                }

                supports = s.Select((p, idx) =>
                    new LevelPoint(
                        Price: Math.Round(p, 2),
                        Strength: Math.Round(0.55 - idx * 0.08, 3), // 0.55, 0.47, 0.39...
                        Touches: 1,
                        FirstTouch: lastTouch,
                        LastTouch: lastTouch
                    )
                ).ToList();
            }

            // If resistances empty: derive from rolling closes (no High)
            if (resistances.Count == 0)
            {
                var r = new List<double>
        {
            SafeMaxClose(slice, 20),
            SafeMaxClose(slice, 60),
            SafeMaxClose(slice, 120)
        }
                .Where(x => x > lastClose)
                .Distinct()
                .OrderBy(x => x)
                .Take(4)
                .ToList();

                // If still nothing (e.g., lastClose already at max), force 2 levels above price
                if (r.Count == 0)
                {
                    r.Add(lastClose * 1.02);
                    r.Add(lastClose * 1.05);
                }

                resistances = r.Select((p, idx) =>
                    new LevelPoint(
                        Price: Math.Round(p, 2),
                        Strength: Math.Round(0.55 - idx * 0.08, 3),
                        Touches: 1,
                        FirstTouch: lastTouch,
                        LastTouch: lastTouch
                    )
                ).ToList();
            }

            // Limit to top few (keep strongest + closest)
            supports = supports
                .OrderByDescending(x => x.Strength)
                .ThenByDescending(x => x.Price)
                .Take(6)
                .ToList();

            resistances = resistances
                .OrderByDescending(x => x.Strength)
                .ThenBy(x => x.Price)
                .Take(6)
                .ToList();

            return (supports, resistances);
        }

        private static double SafeMinLow(List<EodPoint> slice, int n)
        {
            var seg = slice.TakeLast(Math.Min(n, slice.Count)).Select(x => x.Low).Where(x => x > 0).ToList();
            return seg.Count > 0 ? seg.Min() : 0;
        }

        private static double SafeMaxClose(List<EodPoint> slice, int n)
        {
            var seg = slice.TakeLast(Math.Min(n, slice.Count)).Select(x => x.Close).Where(x => x > 0).ToList();
            return seg.Count > 0 ? seg.Max() : 0;
        }

        private static List<LevelPoint> Cluster(
            List<Candidate> candidates,
            double tolPct,
            int minTouches,
            DateTimeOffset lastDate)
        {
            if (candidates.Count == 0) return new();

            candidates = candidates.OrderBy(c => c.Price).ToList();
            var clusters = new List<List<Candidate>>();

            foreach (var c in candidates)
            {
                bool added = false;
                foreach (var cl in clusters)
                {
                    double center = cl.Average(x => x.Price);
                    double tol = center * (tolPct / 100.0);

                    if (Math.Abs(c.Price - center) <= tol)
                    {
                        cl.Add(c);
                        added = true;
                        break;
                    }
                }
                if (!added) clusters.Add(new List<Candidate> { c });
            }

            var result = new List<LevelPoint>();

            foreach (var cl in clusters)
            {
                if (cl.Count < minTouches) continue;

                double price = cl.Average(x => x.Price);
                int touches = cl.Count;

                DateTimeOffset first = cl.Min(x => x.Date);
                DateTimeOffset last = cl.Max(x => x.Date);

                double recencyDays = (lastDate - last).TotalDays;
                double recencyWeight = Math.Exp(-recencyDays / 120.0); // 4 months half-life

                double avgVol = cl.Average(x => x.Volume);
                double volumeWeight = Math.Clamp(avgVol / candidates.Average(x => x.Volume), 0.7, 1.3);

                double strength = Math.Min(1.0,
                    (touches / 3.0) * recencyWeight * volumeWeight
                );

                result.Add(new LevelPoint(
                    Price: Math.Round(price, 2),
                    Strength: Math.Round(strength, 3),
                    Touches: touches,
                    FirstTouch: first,
                    LastTouch: last
                ));
            }

            return result
                .OrderByDescending(l => l.Strength)
                .ToList();
        }
        private static (List<LevelPoint> supports, List<LevelPoint> resistances) FallbackLevels(List<EodPoint> slice)
        {
            double lastClose = slice[^1].Close;
            var date = slice[^1].Date;

            var supports = new List<LevelPoint>
    {
        new LevelPoint(Math.Round(lastClose * 0.97, 2), 0.25, 1, date, date)
    };

            var resistances = new List<LevelPoint>
    {
        new LevelPoint(Math.Round(lastClose * 1.03, 2), 0.25, 1, date, date)
    };

            return (supports, resistances);
        }


        // Nearest *relevant* levels around a reference price.
        // This avoids old far-away levels getting picked incorrectly.
        public static (List<LevelPoint> supports, List<LevelPoint> resistances) GetNearestLevels(
            IReadOnlyList<LevelPoint> supports,
            IReadOnlyList<LevelPoint> resistances,
            double referencePrice,
            int maxEach = 4,
            double maxDistancePct = 18.0)
        {
            double maxDist = referencePrice * (maxDistancePct / 100.0);

            var s = supports
                .Where(x => x.Price < referencePrice && (referencePrice - x.Price) <= maxDist)
                .OrderBy(x => (referencePrice - x.Price))     // closest first
                .ThenByDescending(x => x.Strength)            // then strongest
                .Take(maxEach)
                .ToList();

            var r = resistances
                .Where(x => x.Price > referencePrice && (x.Price - referencePrice) <= maxDist)
                .OrderBy(x => (x.Price - referencePrice))     // closest first
                .ThenByDescending(x => x.Strength)
                .Take(maxEach)
                .ToList();

            return (s, r);
        }

        // Targets = next resistances above a reference (buy/current) price
        public static List<double> GetTargetsFromResistances(IReadOnlyList<LevelPoint> resistances, double referencePrice, int count = 3)
        {
            return resistances
                .Where(x => x.Price > referencePrice)
                .OrderBy(x => x.Price)
                .Take(count)
                .Select(x => Math.Round(x.Price, 2))
                .ToList();
        }

        private sealed record Candidate(double Price, double Volume, DateTimeOffset Date);
    }
}
