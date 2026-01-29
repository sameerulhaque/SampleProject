using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    // IMPORTANT LIMITATION (your data):
    // We only have Close + Low + Volume. No High/Open.
    // So patterns are detected using Close pivots (for "highs") and Low pivots (for "lows") as approximation.
    // This is still quite useful for PSX EOD, but treat confidence as heuristic.
    public static class PatternDetector
    {
        public static List<PatternMatch> DetectAll(IReadOnlyList<EodPoint> data)
        {
            var close = data.Select(x => x.Close).ToArray();
            var low = data.Select(x => x.Low).ToArray();

            var res = new List<PatternMatch>();

            // Use a rolling recent window for pattern scans
            int start = Math.Max(0, close.Length - 400);
            var c = close.Skip(start).ToArray();
            var l = low.Skip(start).ToArray();
            var offset = start;

            res.AddRange(DetectDoubleTopBottom(c, l, data, offset));
            res.AddRange(DetectHeadAndShoulders(c, data, offset));
            res.AddRange(DetectTriangles(c, l, data, offset));
            res.AddRange(DetectFlagsPennants(c, data, offset));
            res.AddRange(DetectCupAndHandle(c, data, offset));
            res.AddRange(DetectWedges(c, l, data, offset));
            var channel = DetectRisingChannel(data);
            if (channel != null) res.Add(channel);

            // keep only best few by confidence
            return res.OrderByDescending(x => x.Confidence).Take(5).ToList();
        }

        private static IEnumerable<PatternMatch> DetectDoubleTopBottom(double[] close, double[] low, IReadOnlyList<EodPoint> data, int offset)
        {
            var matches = new List<PatternMatch>();

            // Double Bottom using low pivots
            var pivL = Indicators.PivotLows(low, 3);
            if (pivL.Count >= 2)
            {
                var (found, neckline, conf) = TryDoubleBottom(low, close, pivL);
                if (found)
                    matches.Add(new PatternMatch(
                        PatternType.DoubleBottom, PatternClass.Reversal, conf,
                        data[offset + pivL[^2]].Date, data[offset + pivL[^1]].Date, neckline,
                        Note: "Approx using Low pivots + Close neckline"));
            }

            // Double Top using close pivots
            var pivH = Indicators.PivotHighs(close, 3);
            if (pivH.Count >= 2)
            {
                var (found, neckline, conf) = TryDoubleTop(close, pivH);
                if (found)
                    matches.Add(new PatternMatch(
                        PatternType.DoubleTop, PatternClass.Reversal, conf,
                        data[offset + pivH[^2]].Date, data[offset + pivH[^1]].Date, neckline,
                        Note: "Approx using Close pivots"));
            }

            return matches;
        }

        private static (bool found, double neckline, double confidence) TryDoubleBottom(double[] low, double[] close, List<int> pivL, double tolPct = 2.5)
        {
            int i1 = pivL[^2];
            int i2 = pivL[^1];
            if (i2 - i1 < 10) return (false, 0, 0);

            double l1 = low[i1], l2 = low[i2];
            if (l1 <= 0 || l2 <= 0) return (false, 0, 0);

            double pctDiff = Math.Abs(l2 - l1) / ((l1 + l2) / 2.0) * 100.0;
            if (pctDiff > tolPct) return (false, 0, 0);

            double neckline = close.Skip(i1).Take(i2 - i1 + 1).Max();
            bool breakout = close[^1] > neckline * 1.005;

            double conf = 0.55;
            conf += Math.Max(0, (tolPct - pctDiff) / tolPct) * 0.25;
            if (breakout) conf += 0.15;

            return (breakout, neckline, Math.Min(1.0, conf));
        }

        private static (bool found, double neckline, double confidence) TryDoubleTop(double[] close, List<int> pivH, double tolPct = 2.5)
        {
            int i1 = pivH[^2];
            int i2 = pivH[^1];
            if (i2 - i1 < 10) return (false, 0, 0);

            double p1 = close[i1], p2 = close[i2];
            if (p1 <= 0 || p2 <= 0) return (false, 0, 0);

            double pctDiff = Math.Abs(p2 - p1) / ((p1 + p2) / 2.0) * 100.0;
            if (pctDiff > tolPct) return (false, 0, 0);

            double neckline = close.Skip(i1).Take(i2 - i1 + 1).Min();
            bool breakdown = close[^1] < neckline * 0.995;

            double conf = 0.55;
            conf += Math.Max(0, (tolPct - pctDiff) / tolPct) * 0.25;
            if (breakdown) conf += 0.15;

            return (breakdown, neckline, Math.Min(1.0, conf));
        }

        private static IEnumerable<PatternMatch> DetectHeadAndShoulders(double[] close, IReadOnlyList<EodPoint> data, int offset)
        {
            var matches = new List<PatternMatch>();
            var pivH = Indicators.PivotHighs(close, 3);
            if (pivH.Count < 3) return matches;

            // take last 5 pivot highs, search triplets
            var candidates = pivH.Skip(Math.Max(0, pivH.Count - 7)).ToList();
            for (int i = 0; i + 2 < candidates.Count; i++)
            {
                int ls = candidates[i];
                int head = candidates[i + 1];
                int rs = candidates[i + 2];

                double pLs = close[ls];
                double pH = close[head];
                double pRs = close[rs];

                // head must be highest, shoulders similar (within 4%)
                if (!(pH > pLs && pH > pRs)) continue;
                double shoulderDiff = Math.Abs(pLs - pRs) / ((pLs + pRs) / 2.0) * 100.0;
                if (shoulderDiff > 4.0) continue;

                // neckline = min close between LS->Head and Head->RS (approx since no lows between)
                double neck1 = close.Skip(ls).Take(head - ls + 1).Min();
                double neck2 = close.Skip(head).Take(rs - head + 1).Min();
                double neckline = Math.Max(neck1, neck2);

                bool breakdown = close[^1] < neckline * 0.995;
                double conf = 0.55;
                conf += Math.Min(0.25, (pH - Math.Max(pLs, pRs)) / Math.Max(1e-9, pH));
                conf += breakdown ? 0.15 : 0.0;

                matches.Add(new PatternMatch(
                    PatternType.HeadAndShoulders, PatternClass.Reversal, Math.Min(1.0, conf),
                    data[offset + ls].Date, data[offset + rs].Date, neckline,
                    Note: "Approx using Close pivot highs + Close-based neckline"
                ));

                // Inverse H&S (bullish) using pivot lows on close (approx)
                // For inverse, we can mirror by checking pivot lows in close series
            }

            // Inverse Head & Shoulders approximation (using pivot lows on close)
            var pivL = Indicators.PivotLows(close, 3);
            if (pivL.Count >= 3)
            {
                var cands = pivL.Skip(Math.Max(0, pivL.Count - 7)).ToList();
                for (int i = 0; i + 2 < cands.Count; i++)
                {
                    int ls = cands[i];
                    int head = cands[i + 1];
                    int rs = cands[i + 2];

                    double pLs = close[ls];
                    double pH = close[head];
                    double pRs = close[rs];

                    // head must be lowest, shoulders similar
                    if (!(pH < pLs && pH < pRs)) continue;
                    double shoulderDiff = Math.Abs(pLs - pRs) / ((pLs + pRs) / 2.0) * 100.0;
                    if (shoulderDiff > 4.0) continue;

                    // neckline = max close between LS->Head and Head->RS
                    double neck1 = close.Skip(ls).Take(head - ls + 1).Max();
                    double neck2 = close.Skip(head).Take(rs - head + 1).Max();
                    double neckline = Math.Min(neck1, neck2);

                    bool breakout = close[^1] > neckline * 1.005;
                    double conf = 0.55;
                    conf += Math.Min(0.25, (Math.Min(pLs, pRs) - pH) / Math.Max(1e-9, Math.Min(pLs, pRs)));
                    conf += breakout ? 0.15 : 0.0;

                    matches.Add(new PatternMatch(
                        PatternType.InverseHeadAndShoulders, PatternClass.Reversal, Math.Min(1.0, conf),
                        data[offset + ls].Date, data[offset + rs].Date, neckline,
                        Note: "Approx inverse H&S using Close pivot lows"
                    ));
                }
            }

            return matches;
        }

        private static IEnumerable<PatternMatch> DetectTriangles(double[] close, double[] low, IReadOnlyList<EodPoint> data, int offset)
        {
            var matches = new List<PatternMatch>();

            // Use last ~80 bars for triangle detection
            int n = Math.Min(120, close.Length);
            if (n < 60) return matches;

            var c = close.Skip(close.Length - n).ToArray();
            var l = low.Skip(low.Length - n).ToArray();
            int baseIdx = close.Length - n;

            var pivH = Indicators.PivotHighs(c, 3);
            var pivL = Indicators.PivotLows(l, 3); // lows from low series

            if (pivH.Count < 2 || pivL.Count < 2) return matches;

            // take last 3 highs/lows
            var highs = pivH.Skip(Math.Max(0, pivH.Count - 3)).Select(i => (i, c[i])).ToList();
            var lows  = pivL.Skip(Math.Max(0, pivL.Count - 3)).Select(i => (i, l[i])).ToList();

            if (highs.Count < 2 || lows.Count < 2) return matches;

            double highSlope = Slope(highs[0], highs[^1]);
            double lowSlope  = Slope(lows[0], lows[^1]);

            // Determine type
            // Ascending: highSlope ~ 0, lowSlope > 0
            // Descending: highSlope < 0, lowSlope ~ 0
            // Sym: highSlope < 0 and lowSlope > 0 (converging)
            double hs = highSlope;
            double ls = lowSlope;

            double flatTol = 0.00015; // slope tolerance scaled by price/index
            double conf = 0.55;

            // "convergence" check: range shrinking
            double rangeStart = highs[0].Item2 - lows[0].Item2;
            double rangeEnd = highs[^1].Item2 - lows[^1].Item2;
            bool converging = rangeEnd < rangeStart * 0.8;

            if (Math.Abs(hs) <= flatTol && ls > flatTol && converging)
            {
                matches.Add(new PatternMatch(PatternType.TriangleAscending, PatternClass.Continuation, conf + 0.15,
                    data[offset + baseIdx + lows[0].Item1].Date,
                    data[offset + baseIdx + highs[^1].Item1].Date,
                    Level1: highs[^1].Item2,
                    Level2: lows[^1].Item2,
                    Note: "Ascending triangle approx (Close highs flat, Low lows rising)"
                ));
            }
            else if (hs < -flatTol && Math.Abs(ls) <= flatTol && converging)
            {
                matches.Add(new PatternMatch(PatternType.TriangleDescending, PatternClass.Continuation, conf + 0.15,
                    data[offset + baseIdx + highs[0].Item1].Date,
                    data[offset + baseIdx + lows[^1].Item1].Date,
                    Level1: highs[^1].Item2,
                    Level2: lows[^1].Item2,
                    Note: "Descending triangle approx (Close highs falling, Low lows flat)"
                ));
            }
            else if (hs < -flatTol && ls > flatTol && converging)
            {
                matches.Add(new PatternMatch(PatternType.TriangleSymmetrical, PatternClass.Bilateral, conf + 0.10,
                    data[offset + baseIdx + highs[0].Item1].Date,
                    data[offset + baseIdx + highs[^1].Item1].Date,
                    Level1: highs[^1].Item2,
                    Level2: lows[^1].Item2,
                    Note: "Symmetrical triangle approx (converging highs/lows)"
                ));
            }

            return matches;
        }

        private static IEnumerable<PatternMatch> DetectFlagsPennants(double[] close, IReadOnlyList<EodPoint> data, int offset)
        {
            var matches = new List<PatternMatch>();

            // Flag/Pennant heuristic:
            // 1) strong impulse move in last 10-20 bars (ROC up/down)
            // 2) then tight consolidation 8-20 bars with reduced range
            int n = close.Length;
            if (n < 60) return matches;

            int impulse = 15;
            int cons = 12;

            var impulseStart = n - (impulse + cons) - 1;
            if (impulseStart < 0) return matches;

            var impulseWindow = close.Skip(impulseStart).Take(impulse).ToArray();
            var consWindow = close.Skip(impulseStart + impulse).Take(cons).ToArray();

            double impMove = (impulseWindow[^1] - impulseWindow[0]) / Math.Max(1e-9, impulseWindow[0]) * 100.0;
            double consRange = (consWindow.Max() - consWindow.Min()) / Math.Max(1e-9, consWindow.Min()) * 100.0;

            bool impulseUp = impMove >= 8.0;
            bool impulseDown = impMove <= -8.0;

            if ((impulseUp || impulseDown) && consRange <= 4.0)
            {
                // pennant if range is shrinking within cons window
                double firstHalf = (consWindow.Take(cons/2).Max() - consWindow.Take(cons/2).Min());
                double secondHalf = (consWindow.Skip(cons/2).Max() - consWindow.Skip(cons/2).Min());
                bool shrinking = secondHalf < firstHalf * 0.8;

                var type = shrinking ? PatternType.Pennant : PatternType.Flag;
                var cls = PatternClass.Continuation;
                double conf = 0.60 + (shrinking ? 0.10 : 0.05);

                matches.Add(new PatternMatch(
                    type, cls, Math.Min(1.0, conf),
                    data[offset + impulseStart].Date,
                    data[offset + (n-1)].Date,
                    Note: $"Impulse {impMove:F1}% then consolidation range {consRange:F1}% (approx)"
                ));
            }

            return matches;
        }

        private static IEnumerable<PatternMatch> DetectCupAndHandle(double[] close, IReadOnlyList<EodPoint> data, int offset)
        {
            var matches = new List<PatternMatch>();

            // Cup & Handle heuristic (bullish continuation):
            // - prior peak (left rim), rounded decline to bottom, recovery to near rim
            // - small handle pullback (5-15 bars) not deeper than ~1/3 of cup depth
            int n = close.Length;
            if (n < 150) return matches;

            int lookback = 140;
            var w = close.Skip(n - lookback).ToArray();
            int baseIdx = n - lookback;

            // find left rim as max in first 40 bars
            int rimL = ArgMax(w, 0, 45);
            double rimPrice = w[rimL];

            // bottom as min after rimL in next 60 bars
            int bottom = ArgMin(w, rimL+5, rimL+80);
            double bottomPrice = w[bottom];

            // right rim recovery: max after bottom in next 60 bars
            int rimR = ArgMax(w, bottom+10, Math.Min(lookback-1, bottom+80));
            double rimRPrice = w[rimR];

            // rims should be close (within 6%)
            if (rimPrice <= 0 || rimRPrice <= 0) return matches;
            double rimDiff = Math.Abs(rimRPrice - rimPrice) / ((rimRPrice + rimPrice)/2.0) * 100.0;
            if (rimDiff > 6.0) return matches;

            // cup depth meaningful
            double depthPct = (rimPrice - bottomPrice) / Math.Max(1e-9, rimPrice) * 100.0;
            if (depthPct < 8.0) return matches;

            // handle: last 5-20 bars after rimR show small pullback
            int handleStart = rimR + 1;
            int handleLen = Math.Min(18, lookback - handleStart - 1);
            if (handleLen < 6) return matches;

            var handle = w.Skip(handleStart).Take(handleLen).ToArray();
            double handleDropPct = (rimRPrice - handle.Min()) / Math.Max(1e-9, rimRPrice) * 100.0;

            // handle shouldn't be too deep
            if (handleDropPct > depthPct / 3.0) return matches;

            // breakout: last close above rim
            bool breakout = close[^1] > rimPrice * 1.005;

            double conf = 0.58;
            conf += Math.Min(0.18, depthPct / 40.0);
            conf += breakout ? 0.15 : 0.0;

            matches.Add(new PatternMatch(
                PatternType.CupAndHandle, PatternClass.Continuation, Math.Min(1.0, conf),
                data[offset + baseIdx + rimL].Date,
                data[offset + baseIdx + (handleStart + handleLen - 1)].Date,
                Level1: rimPrice,
                Note: $"Cup depth {depthPct:F1}%, handle drop {handleDropPct:F1}% (approx)"
            ));

            return matches;
        }

        private static IEnumerable<PatternMatch> DetectWedges(double[] close, double[] low, IReadOnlyList<EodPoint> data, int offset)
        {
            var matches = new List<PatternMatch>();

            // Wedge heuristic using last ~100 bars:
            // Rising wedge: both highs and lows rising, but lows rise faster than highs (converging)
            // Falling wedge: both falling, but highs fall faster than lows (converging) -> often bullish reversal
            int n = close.Length;
            if (n < 80) return matches;

            int wlen = 100;
            var c = close.Skip(Math.Max(0, n - wlen)).ToArray();
            var l = low.Skip(Math.Max(0, n - wlen)).ToArray();
            int baseIdx = n - c.Length;

            var pivH = Indicators.PivotHighs(c, 3);
            var pivL = Indicators.PivotLows(l, 3);

            if (pivH.Count < 2 || pivL.Count < 2) return matches;

            var highs = pivH.Skip(Math.Max(0, pivH.Count - 3)).Select(i => (i, c[i])).ToList();
            var lows  = pivL.Skip(Math.Max(0, pivL.Count - 3)).Select(i => (i, l[i])).ToList();

            if (highs.Count < 2 || lows.Count < 2) return matches;

            double hs = Slope(highs[0], highs[^1]);
            double ls = Slope(lows[0], lows[^1]);

            // convergence check
            double rangeStart = highs[0].Item2 - lows[0].Item2;
            double rangeEnd = highs[^1].Item2 - lows[^1].Item2;
            bool converging = rangeEnd < rangeStart * 0.8;

            if (!converging) return matches;

            double conf = 0.58;

            if (hs > 0 && ls > 0 && ls > hs * 1.2)
            {
                matches.Add(new PatternMatch(
                    PatternType.RisingWedge, PatternClass.Reversal, Math.Min(1.0, conf + 0.12),
                    data[offset + baseIdx + lows[0].Item1].Date,
                    data[offset + baseIdx + highs[^1].Item1].Date,
                    Level1: lows[^1].Item2,
                    Level2: highs[^1].Item2,
                    Note: "Rising wedge approx (bearish risk)"
                ));
            }
            else if (hs < 0 && ls < 0 && hs < ls * 1.2) // highs falling faster (more negative)
            {
                matches.Add(new PatternMatch(
                    PatternType.FallingWedge, PatternClass.Reversal, Math.Min(1.0, conf + 0.12),
                    data[offset + baseIdx + highs[0].Item1].Date,
                    data[offset + baseIdx + lows[^1].Item1].Date,
                    Level1: lows[^1].Item2,
                    Level2: highs[^1].Item2,
                    Note: "Falling wedge approx (often bullish reversal)"
                ));
            }

            return matches;
        }


        private static PatternMatch? DetectRisingChannel(IReadOnlyList<EodPoint> data, int lookback = 120, double maxSlopeDiffPct = 25.0)
        {
            // Rising (Ascending) Channel using Close (upper) and Low (lower) pivots.
            if (data.Count < Math.Max(60, lookback)) return null;

            int start = Math.Max(0, data.Count - lookback);
            var slice = data.Skip(start).ToList();

            var closes = slice.Select(x => x.Close).ToArray();
            var lows = slice.Select(x => x.Low).ToArray();

            var highPivots = Indicators.PivotHighs(closes, 3);
            var lowPivots = Indicators.PivotLows(lows, 3);

            if (highPivots.Count < 2 || lowPivots.Count < 2) return null;

            int h1 = highPivots[^2], h2 = highPivots[^1];
            int l1 = lowPivots[^2], l2 = lowPivots[^1];

            if (h2 <= h1 || l2 <= l1) return null;

            double highSlope = (closes[h2] - closes[h1]) / Math.Max(1.0, (h2 - h1));
            double lowSlope = (lows[l2] - lows[l1]) / Math.Max(1.0, (l2 - l1));

            if (highSlope <= 0 || lowSlope <= 0) return null;

            double slopeDiffPct = Math.Abs(highSlope - lowSlope) / Math.Max(Math.Abs(lowSlope), 1e-9) * 100.0;
            if (slopeDiffPct > maxSlopeDiffPct) return null;

            double upper = closes[h2];
            double lower = lows[l2];
            if (upper <= lower * 1.01) return null;

            double confidence = 0.55 + (1.0 - (slopeDiffPct / maxSlopeDiffPct)) * 0.35;
            confidence = Math.Min(0.90, Math.Max(0.55, confidence));

            return new PatternMatch(
                PatternType.RisingChannel,
                PatternClass.Continuation,
                confidence,
                slice[l1].Date,
                slice[h2].Date,
                Level1: upper,
                Level2: lower,
                Note: "Rising (Ascending) Channel"
            );
        }

        private static double Slope((int idx, double price) a, (int idx, double price) b)
        {
            int dx = Math.Max(1, b.idx - a.idx);
            return (b.price - a.price) / dx;
        }

        private static int ArgMax(double[] arr, int from, int toExclusive)
        {
            from = Math.Max(0, from);
            toExclusive = Math.Min(arr.Length, toExclusive);
            int best = from;
            double max = double.NegativeInfinity;
            for (int i = from; i < toExclusive; i++)
                if (arr[i] > max) { max = arr[i]; best = i; }
            return best;
        }

        private static int ArgMin(double[] arr, int from, int toExclusive)
        {
            from = Math.Max(0, from);
            toExclusive = Math.Min(arr.Length, toExclusive);
            int best = from;
            double min = double.PositiveInfinity;
            for (int i = from; i < toExclusive; i++)
                if (arr[i] < min) { min = arr[i]; best = i; }
            return best;
        }

        public static List<double> BuildPatternAwareTargets(
            RecommendationResult rec,
            IReadOnlyList<EodPoint> data,
            double currentPrice,
            double stopLoss,
            int maxTargets = 3)
        {
            double basePrice = rec.Plan?.SuggestedBuyPrice > 0 ? rec.Plan.SuggestedBuyPrice : currentPrice;

            // 1) Always prefer valid overhead resistances (above current price)
            var resistanceTargets = (rec.Targets ?? new List<double>())
                .Where(t => t > currentPrice)
                .OrderBy(t => t)
                .ToList();

            if (resistanceTargets.Count >= maxTargets)
                return resistanceTargets.Take(maxTargets).Select(x => Math.Round(x, 2)).ToList();

            // 2) If not enough overhead targets (price discovery / breakout),
            //    add pattern-aware "measured move" extensions.
            var ext = new List<double>(resistanceTargets);

            // Pick best bullish/neutral patterns (ignore bearish reversal patterns when trend is bullish)
            var patterns = (rec.PatternMatches ?? new List<PatternMatch>())
                .OrderByDescending(p => p.Confidence)
                .ToList();

            // Helper: get window indices by pattern dates (safe fallbacks)
            (int s, int e) GetWindow(PatternMatch pm, int fallbackBars = 140)
            {
                int n = data.Count;
                if (n == 0) return (0, 0);

                int end = n - 1;
                int start = Math.Max(0, n - fallbackBars);

                if (pm.Start.HasValue)
                {
                    int idx = IndexAtOrAfter(data, pm.Start.Value);
                    if (idx >= 0) start = idx;
                }
                if (pm.End.HasValue)
                {
                    int idx = IndexAtOrBefore(data, pm.End.Value);
                    if (idx >= 0) end = idx;
                }

                if (end < start) (start, end) = (Math.Max(0, end - fallbackBars), end);
                return (start, end);
            }

            // Helper: add unique targets that are above current price
            void AddTarget(double t)
            {
                if (double.IsNaN(t) || double.IsInfinity(t)) return;
                if (t <= currentPrice * 1.002) return; // must be meaningfully above current
                t = Math.Round(t, 2);
                if (!ext.Any(x => Math.Abs(x - t) <= Math.Max(0.02, t * 0.001))) // avoid near-duplicates
                    ext.Add(t);
            }

            // Pattern-aware measured moves
            foreach (var pm in patterns)
            {
                // If we already have enough targets, stop
                if (ext.Count >= maxTargets) break;

                // Keep only bullish/continuation/bilateral patterns for upside targets
                // (Reversal patterns can still be bullish like DoubleBottom / Inverse H&S)
                bool bullishReversal =
                    pm.Type == PatternType.DoubleBottom ||
                    pm.Type == PatternType.InverseHeadAndShoulders ||
                    pm.Type == PatternType.CupAndHandle ||
                    pm.Type == PatternType.FallingWedge;

                bool acceptable =
                    pm.Class == PatternClass.Continuation ||
                    pm.Class == PatternClass.Bilateral ||
                    bullishReversal;

                if (!acceptable) continue;

                var (s, e) = GetWindow(pm);
                if (e <= s) continue;

                double windowMinLow = data.Skip(s).Take(e - s + 1).Min(x => x.Low);
                double windowMaxClose = data.Skip(s).Take(e - s + 1).Max(x => x.Close);

                // If detector provides two levels (upper/lower), we can estimate "height" of structure
                double? l1 = pm.Level1;
                double? l2 = pm.Level2;
                double height = 0;

                if (l1.HasValue && l2.HasValue && l1.Value > 0 && l2.Value > 0)
                    height = Math.Abs(l1.Value - l2.Value);

                // Breakout reference (where to project from)
                // Prefer: breakout/neckline if provided, else max(close/current/base)
                double breakoutRef =
                    (l1.HasValue && l1.Value > 0) ? Math.Max(l1.Value, basePrice) : Math.Max(windowMaxClose, basePrice);

                // Confidence scaling: low confidence -> smaller projection
                double conf = Math.Clamp(pm.Confidence, 0.35, 1.0);
                double scale = 0.75 + (0.55 * conf); // 0.94..1.30

                switch (pm.Type)
                {
                    // ===== Continuation / Bilateral structures =====
                    case PatternType.TriangleAscending:
                    case PatternType.TriangleDescending:
                    case PatternType.TriangleSymmetrical:
                        {
                            // Height-based measured move: breakout + height
                            if (height <= 0) height = (windowMaxClose - windowMinLow) * 0.55;
                            AddTarget(breakoutRef + height * 1.00 * scale);
                            AddTarget(breakoutRef + height * 1.618 * scale);
                            break;
                        }

                    case PatternType.RisingWedge:
                    case PatternType.FallingWedge:
                        {
                            // Wedge measured move: often smaller than triangle; use ~0.8*height
                            if (height <= 0) height = (windowMaxClose - windowMinLow) * 0.45;
                            AddTarget(breakoutRef + height * 0.80 * scale);
                            AddTarget(breakoutRef + height * 1.27 * scale);
                            break;
                        }

                    case PatternType.Flag:
                    case PatternType.Pennant:
                        {
                            // Flagpole projection:
                            // Approx pole = impulse range in early part of window.
                            // (We don't store pole explicitly, so approximate from first 1/3 of window.)
                            int len = e - s + 1;
                            int poleEnd = s + Math.Max(10, len / 3);
                            poleEnd = Math.Min(poleEnd, e);

                            double poleMin = data.Skip(s).Take(poleEnd - s + 1).Min(x => x.Close);
                            double poleMax = data.Skip(s).Take(poleEnd - s + 1).Max(x => x.Close);
                            double pole = Math.Max(0, poleMax - poleMin);

                            if (pole <= 0) pole = (windowMaxClose - windowMinLow) * 0.60;

                            AddTarget(breakoutRef + pole * 1.00 * scale);
                            AddTarget(breakoutRef + pole * 1.50 * scale);
                            break;
                        }

                    case PatternType.CupAndHandle:
                        {
                            // Cup & Handle projection:
                            // Target = breakout (rim) + cup depth
                            // rim ~ Level1, depth = rim - minLow in window
                            double rim = (l1.HasValue && l1.Value > 0) ? l1.Value : breakoutRef;
                            double depth = Math.Max(0, rim - windowMinLow);

                            if (depth <= 0) depth = (windowMaxClose - windowMinLow) * 0.55;

                            AddTarget(rim + depth * 1.00 * scale);
                            AddTarget(rim + depth * 1.618 * scale);
                            break;
                        }

                    // ===== Bullish reversal structures that produce upside projections =====
                    case PatternType.DoubleBottom:
                        {
                            // Double bottom target: neckline + (neckline - bottom)
                            double neckline = (l1.HasValue && l1.Value > 0) ? l1.Value : breakoutRef;
                            double bottom = windowMinLow;
                            double proj = neckline + Math.Max(0, neckline - bottom);
                            AddTarget(proj * (0.98 + 0.04 * conf)); // small conf adjustment
                            AddTarget((neckline + 1.618 * Math.Max(0, neckline - bottom)) * (0.98 + 0.04 * conf));
                            break;
                        }

                    case PatternType.InverseHeadAndShoulders:
                        {
                            // Inverse H&S: neckline + (neckline - headLow)
                            double neckline = (l1.HasValue && l1.Value > 0) ? l1.Value : breakoutRef;
                            double headLow = windowMinLow;
                            double proj = neckline + Math.Max(0, neckline - headLow);
                            AddTarget(proj * (0.98 + 0.04 * conf));
                            AddTarget((neckline + 1.618 * Math.Max(0, neckline - headLow)) * (0.98 + 0.04 * conf));
                            break;
                        }

                    default:
                        break;
                }
            }

            // 3) If still not enough, fallback to R-multiple extensions (always above price in bullish)
            if (ext.Count < 1)
            {
                double risk = basePrice - stopLoss;
                if (risk <= 0) risk = basePrice * 0.03;

                AddTarget(basePrice + 2.0 * risk);
                AddTarget(basePrice + 3.0 * risk);
                AddTarget(basePrice + 4.0 * risk);
            }

            // Clean final: only above currentPrice, sorted, take N
            return ext
                .Where(t => t > currentPrice * 1.002)
                .OrderBy(t => t)
                .Take(maxTargets)
                .Select(t => Math.Round(t, 2))
                .ToList();
        }

        // -------------------------------
        // DATE → INDEX HELPERS
        // -------------------------------
        static int IndexAtOrAfter(IReadOnlyList<EodPoint> data, DateTimeOffset dt)
        {
            for (int i = 0; i < data.Count; i++)
                if (data[i].Date >= dt) return i;
            return -1;
        }

        static int IndexAtOrBefore(IReadOnlyList<EodPoint> data, DateTimeOffset dt)
        {
            for (int i = data.Count - 1; i >= 0; i--)
                if (data[i].Date <= dt) return i;
            return -1;
        }

        // -------------------------------
        // Example usage (plug into your DB mapping code)
        // -------------------------------
        // var targets = BuildPatternAwareTargets(rec, eodData, currentPrice, stopLoss);
        // string TargetsCsv = targets.Count > 0 ? string.Join(",", targets.Select(t => t.ToString("0.##"))) : null;


    }


}
