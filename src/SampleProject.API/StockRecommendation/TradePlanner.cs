using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class TradePlanner
    {
        public static TradePlan BuildPlan(
        IReadOnlyList<EodPoint> data,
        double relVol20,
        bool breakoutWithVol,
        double ema20Value,
        IReadOnlyList<LevelPoint>? resistances = null,
        IReadOnlyList<LevelPoint>? supports = null,
        double? breakoutLevel = null,
        int swingLookback = 30,
        double stopBufferPct = 0.7)
        {
            var close = data.Select(x => x.Close).ToArray();
            var low = data.Select(x => x.Low).ToArray();

            double lastClose = close[^1];
            double prev20High = close.Skip(Math.Max(0, close.Length - 21)).Take(20).Max();

            int from = Math.Max(0, low.Length - swingLookback);
            double swingLow = low.Skip(from).Min();

            string planType;
            double suggestedBuy;
            var notes = new List<string>();

            if (breakoutWithVol)
            {
                planType = "BREAKOUT";
                var level = breakoutLevel ?? prev20High;

                // breakout entry must be >= breakout level, but don't chase too far
                suggestedBuy = Math.Max(level, lastClose);

                notes.Add("Breakout plan: buy on/near breakout level with volume confirmation.");
            }
            else
            {
                planType = "LIMIT";

                // ---- FIX: LIMIT entry must not be above current price ----
                // If EMA20 is above lastClose, use lastClose (or nearest support) instead.
                double ema = (!double.IsNaN(ema20Value) && ema20Value > 0) ? ema20Value : lastClose;

                // Prefer nearest support just below price (PSX pullback buy)
                double? nearSupport = supports?
                    .Where(s => s.Price <= lastClose)
                    .OrderByDescending(s => s.Price)
                    .Select(s => (double?)s.Price)
                    .FirstOrDefault();

                // Entry logic:
                // - If EMA20 below current: buy near EMA20
                // - If EMA20 above current: buy near current or near support (NOT above)
                if (ema <= lastClose)
                    suggestedBuy = ema;
                else
                    suggestedBuy = nearSupport ?? lastClose;

                notes.Add("Pullback plan: place limit below/near current price (EMA20/support area).");
            }

            // Stop: below recent swing low with buffer
            var stop = swingLow * (1.0 - stopBufferPct / 100.0);
            var riskPct = (suggestedBuy - stop) / Math.Max(1e-9, suggestedBuy) * 100.0;

            // Targets from resistances above entry (skip below)
            double? tp1 = null;
            double? tp2 = null;
            if (resistances != null && resistances.Count > 0)
            {
                var t = resistances
                    .Where(x => x.Price > suggestedBuy)
                    .OrderBy(x => x.Price)
                    .Take(2)
                    .Select(x => Math.Round(x.Price, 2))
                    .ToList();

                if (t.Count > 0) tp1 = t[0];
                if (t.Count > 1) tp2 = t[1];
            }

            // fallback to R-multiples if needed
            if (!tp1.HasValue || !tp2.HasValue)
            {
                var r = suggestedBuy - stop;
                tp1 ??= suggestedBuy + (1.5 * r);
                tp2 ??= suggestedBuy + (3.0 * r);
                notes.Add("Targets fallback to R-multiples (1.5R / 3R).");
            }

            if (relVol20 < 0.85) notes.Add("Volume below average: prefer smaller size / wait for participation.");
            if (relVol20 >= 1.30) notes.Add("Strong participation: signals are more reliable in PSX.");

            return new TradePlan
            {
                SuggestedBuyPrice = Math.Round(suggestedBuy, 2),
                StopLoss = Math.Round(stop, 2),
                TakeProfit1 = Math.Round(tp1.Value, 2),
                TakeProfit2 = Math.Round(tp2.Value, 2),
                RiskPercent = Math.Round(riskPct, 2),
                PlanType = planType,
                Notes = notes
            };
        }


        public static PositionAdvice AdvisePosition(
            IReadOnlyList<EodPoint> data,
            double entryPrice,
            double currentStop,
            double relVol20,
            double upDownVolBal20,
            double obvSlope10,
            double vptSlope10,
            double ema20Slope5,
            double macdHist,
            double macdHistSlope5,
            int trailingLookbackLow = 20,
            double trailBufferPct = 0.6)
        {
            var close = data.Select(x => x.Close).ToArray();
            var low = data.Select(x => x.Low).ToArray();

            double lastClose = close[^1];
            var reasons = new List<string>();
            var metrics = new Dictionary<string, double>
            {
                ["entryPrice"] = entryPrice,
                ["lastClose"] = lastClose,
                ["currentStop"] = currentStop,
                ["relVol20"] = relVol20,
                ["upDownVolBal20"] = upDownVolBal20,
                ["obvSlope10"] = obvSlope10,
                ["vptSlope10"] = vptSlope10,
                ["ema20Slope5"] = ema20Slope5,
                ["macdHist"] = macdHist,
                ["macdHistSlope5"] = macdHistSlope5
            };

            if (lastClose <= currentStop)
            {
                reasons.Add("Price hit/closed below your stop loss.");
                return new PositionAdvice { Decision = "EXIT", ExitPriceHint = Math.Round(lastClose, 2), Reasons = reasons, Metrics = metrics };
            }

            bool distribution = (!double.IsNaN(upDownVolBal20) && upDownVolBal20 <= -0.15) && (obvSlope10 < 0 || vptSlope10 < 0);
            if (distribution) reasons.Add("Distribution: down-volume dominance + OBV/VPT falling.");

            bool momentumWeak = ema20Slope5 < 0 && (macdHist < 0 || macdHistSlope5 < 0);
            if (momentumWeak) reasons.Add("Momentum weakening: EMA20 slope negative + MACD not improving.");

            bool inProfit = lastClose > entryPrice * 1.02;
            if (inProfit)
            {
                int from = Math.Max(0, low.Length - trailingLookbackLow);
                double trailLow = low.Skip(from).Min();
                double newStop = trailLow * (1.0 - trailBufferPct / 100.0);
                newStop = Math.Max(newStop, currentStop);

                if (newStop > currentStop * 1.005)
                {
                    reasons.Add("In profit: consider trailing stop under recent swing low.");
                    return new PositionAdvice
                    {
                        Decision = (distribution || momentumWeak) ? "TRAIL_SL" : "HOLD",
                        NewStopLoss = Math.Round(newStop, 2),
                        Reasons = reasons,
                        Metrics = metrics
                    };
                }
            }

            if ((distribution && momentumWeak) || (distribution && relVol20 >= 1.15))
            {
                reasons.Add("Sell pressure is strong; protect capital (partial exit recommended).");
                return new PositionAdvice { Decision = "PARTIAL_EXIT", ExitPriceHint = Math.Round(lastClose, 2), Reasons = reasons, Metrics = metrics };
            }

            if (relVol20 < 0.85) reasons.Add("Volume weak: avoid adding until participation improves.");
            else reasons.Add("No major sell pressure detected; holding is reasonable.");

            return new PositionAdvice { Decision = "HOLD", Reasons = reasons, Metrics = metrics };
        }
    }
}
