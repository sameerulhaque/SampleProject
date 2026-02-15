using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class IntradayPriorityScore
    {
        /// <summary>
        /// Returns intraday score adjustment.
        /// Use negative values to penalize bad intraday conditions.
        /// </summary>
        public static int Score(string? decision, bool inBuyRange)
        {
            if (string.IsNullOrWhiteSpace(decision))
                return 0;

            decision = decision.Trim().ToUpperInvariant();

            // Hard override: avoid today
            if (decision == "AVOID_TODAY")
                return -30;

            // Boost only if entry is achievable (in buy range)
            if (!inBuyRange)
            {
                // No chasing: intraday cannot promote a stock to top priority
                return 0;
            }

            return decision switch
            {
                "ENTER_NOW" => 20,
                "WAIT_BREAKOUT" => 8,
                "WAIT_PULLBACK" => 5,
                "WAIT" => 3,
                _ => 0
            };
        }
    }

    public static class EntryPriorityScore
    {
        /// <summary>
        /// Returns score 0..50 based purely on entry achievability.
        /// Higher = more actionable right now.
        /// </summary>
        public static (int Score, string Note) Score(double currentPrice, double buyMin, double buyMax)
        {
            if (buyMin <= 0 || buyMax <= 0 || buyMax < buyMin)
                return (0, "Entry: invalid buy range");

            // Inside zone -> best
            if (currentPrice >= buyMin && currentPrice <= buyMax)
            {
                // Bonus: closer to buyMin = better entry (more upside, less risk)
                double width = Math.Max(1e-9, buyMax - buyMin);
                double pos = (currentPrice - buyMin) / width; // 0 at buyMin, 1 at buyMax

                // Score 40..50 (closer to buyMin => closer to 50)
                int score = (int)Math.Round(50 - (pos * 10));
                score = Math.Clamp(score, 40, 50);

                return (score, $"Entry: inside buy range (pos={pos:0.00})");
            }

            // Above zone -> wait for pullback; penalize by distance from buyMax
            if (currentPrice > buyMax)
            {
                double distPct = ((currentPrice - buyMax) / buyMax) * 100.0;

                // 0% above => ~30 points, 1% above => ~18 points, 2% above => ~6 points, >=2.5% => 0
                double raw = 30 - (distPct * 12);
                int score = (int)Math.Round(Math.Clamp(raw, 0, 30));

                return (score, $"Entry: above buy range, wait pullback (+{distPct:0.00}% above buyMax)");
            }

            // Below zone -> risk of breakdown; penalize harder
            {
                double distPct = ((buyMin - currentPrice) / buyMin) * 100.0;

                // 0% below => ~20 points, 1% => 10 points, 2% => 0 points
                double raw = 20 - (distPct * 10);
                int score = (int)Math.Round(Math.Clamp(raw, 0, 20));

                return (score, $"Entry: below buy range (-{distPct:0.00}% below buyMin)");
            }
        }

        public static int BuildRankScore(
     int entryScore50,
     int volumeScore25,
     int trendScore15,
     int rrScore5,
     int intradayAdj // can be negative
 )
        {
            int total = entryScore50 + volumeScore25 + trendScore15 + rrScore5 + intradayAdj;
            return Math.Clamp(total, 0, 100);
        }
    }
    public static class StockRecommender
    {

       
        public static RecommendationResult Evaluate(
            string symbol,
            IReadOnlyList<EodPoint> data,
            double? userEntryPrice = null,
            double? userStopLoss = null)
        {
            if (data == null || data.Count < 10)
            {
                return new RecommendationResult
                {
                    Symbol = symbol,
                    Action = "WAIT",
                    Confidence = "LOW",
                    Score = 0,
                    Reasons = new List<string> { "Not enough history (need at least ~1 year of EOD data)" }
                };
            }

            var close = data.Select(x => x.Close).ToArray();
            var low = data.Select(x => x.Low).ToArray();
            var vol = data.Select(x => x.Volume).ToArray();

            // Levels (support/resistance) - compute early for targets & SL logic
            var (allSupports, allResistances) = SupportResistance.GetLevels(data, window: 360, pivotLR: 3, minTouches: 2);
            var (nearSupports, nearResistances) = SupportResistance.GetNearestLevels(allSupports, allResistances, referencePrice: close[^1], maxEach: 4);

            var ema20 = Indicators.Ema(close, 20);
            var ema50 = Indicators.Ema(close, 50);
            var ema200 = Indicators.Ema(close, 200);
            var roc10 = Indicators.Roc(close, 10);
            var rsi14 = Indicators.Rsi(close, 14);
            var (_, _, hist) = Indicators.Macd(close);

            var obv = Indicators.Obv(close, vol);
            var vpt = Indicators.Vpt(close, vol);
            var volSma20 = Indicators.Sma(vol, 20);

            double score = 0;
            var reasons = new List<string>();
            var metrics = new Dictionary<string, double>();
            var patternsText = new List<string>();

            double lastClose = close[^1];

            // ===== Volume layer (PSX) =====
            double avgVol20 = Indicators.LastValid(volSma20);
            double relVol = (double.IsNaN(avgVol20) || avgVol20 <= 0) ? 1.0 : (vol[^1] / avgVol20);
            metrics["relVol20"] = relVol;

            double upDownBal = VolumeSignals.UpDownVolumeBalance(close, vol, 20);
            metrics["upDownVolBal20"] = upDownBal;

            double obvSlope = Indicators.SlopeLast(obv, 10);
            double vptSlope = Indicators.SlopeLast(vpt, 10);
            metrics["obvSlope10"] = obvSlope;
            metrics["vptSlope10"] = vptSlope;

            double volExp = VolumeSignals.VolumeExpansionRatio(vol, 10);
            metrics["volExpansion10"] = volExp;

            if (relVol >= 1.30) { score += 1.5; reasons.Add($"Volume strong: {relVol:F2}x of 20D avg"); }
            else if (relVol <= 0.85) { score -= 1.0; reasons.Add($"Volume weak: {relVol:F2}x of 20D avg (moves less reliable)"); }

            if (!double.IsNaN(volExp))
            {
                if (volExp >= 1.15) { score += 0.8; reasons.Add($"Volume expanding (10D/prev10D): {volExp:F2}x"); }
                else if (volExp <= 0.90) { score -= 0.4; reasons.Add($"Volume contracting (10D/prev10D): {volExp:F2}x"); }
            }

            if (!double.IsNaN(upDownBal))
            {
                if (upDownBal >= 0.15) { score += 1.0; reasons.Add("Up-volume dominance (accumulation)"); }
                else if (upDownBal <= -0.15) { score -= 1.0; reasons.Add("Down-volume dominance (distribution)"); }
                else reasons.Add("Up/Down volume balance neutral");
            }

            if (obvSlope > 0) { score += 0.9; reasons.Add("OBV rising (accumulation confirms)"); }
            else if (obvSlope < 0) { score -= 0.9; reasons.Add("OBV falling (distribution confirms)"); }

            if (vptSlope > 0) { score += 0.8; reasons.Add("VPT rising (volume confirms price change)"); }
            else if (vptSlope < 0) { score -= 0.8; reasons.Add("VPT falling (volume confirms downside)"); }

            bool breakoutWithVol = VolumeSignals.BreakoutWithVolume(close, vol, volSma20, lookback: 20, minRelVol: 1.35);
            metrics["breakoutWithVol"] = breakoutWithVol ? 1 : 0;
            if (breakoutWithVol) { score += 2.0; reasons.Add("Breakout above 20D high with strong volume"); }

            // ===== Price momentum layer =====
            double ema20Slope = Indicators.SlopeLast(ema20, 5);
            double ema50Slope = Indicators.SlopeLast(ema50, 5);
            metrics["ema20Slope5"] = ema20Slope;
            metrics["ema50Slope5"] = ema50Slope;

            double lastRoc10 = Indicators.LastValid(roc10);
            double lastRsi14 = Indicators.LastValid(rsi14);
            double lastHist = Indicators.LastValid(hist);
            double histSlope = Indicators.SlopeLast(hist, 5);

            metrics["roc10"] = lastRoc10;
            metrics["rsi14"] = lastRsi14;
            metrics["macdHist"] = lastHist;
            metrics["macdHistSlope5"] = histSlope;

            double lastEma200 = Indicators.LastValid(ema200);
            if (!double.IsNaN(lastEma200))
            {
                if (lastClose > lastEma200) { score += 0.8; reasons.Add("Price above EMA200 (trend tailwind)"); }
                else { score -= 0.8; reasons.Add("Price below EMA200 (trend headwind)"); }
            }

            score += ema20Slope > 0 ? 0.7 : -0.7;
            score += ema50Slope > 0 ? 0.5 : -0.5;

            if (!double.IsNaN(lastRoc10)) score += lastRoc10 > 0 ? 0.6 : -0.6;
            if (!double.IsNaN(lastRsi14))
            {
                if (lastRsi14 >= 55) score += 0.5;
                else if (lastRsi14 <= 45) score -= 0.5;
            }

            if (!double.IsNaN(lastHist))
            {
                score += lastHist > 0 ? 0.4 : -0.4;
                score += histSlope > 0 ? 0.3 : -0.3;
            }

            // ===== Pattern layer =====
            var patternMatches = PatternDetector.DetectAll(data);
            foreach (var pm in patternMatches)
            {
                patternsText.Add($"{pm.Type} ({pm.Class}, {pm.Confidence:F2})");
                var w = 0.9 * pm.Confidence;

                if (pm.Class == PatternClass.Continuation)
                {
                    score += (ema20Slope >= 0 ? +1 : -1) * w;
                    reasons.Add($"Pattern: {pm.Type} suggests continuation");
                }
                else if (pm.Class == PatternClass.Reversal)
                {
                    score += (ema20Slope >= 0 ? -1 : +1) * w;
                    reasons.Add($"Pattern: {pm.Type} suggests reversal risk/opportunity");
                }
                else
                {
                    score -= 0.4 * w;
                    reasons.Add($"Pattern: {pm.Type} suggests uncertainty (bilateral)");
                }
            }

            // ===== Levels as "targets" and confidence =====
            if (nearResistances.Count > 0)
            {
                reasons.Add($"Nearest resistance ~{nearResistances[0].Price:F2} (strength {nearResistances[0].Strength:F1})");
                score += 0.2; // slight extra structure
            }
            if (nearSupports.Count > 0)
            {
                reasons.Add($"Nearest support ~{nearSupports[0].Price:F2} (strength {nearSupports[0].Strength:F1})");
                score += 0.2;
            }

            // Clamp
            score = Math.Max(-10, Math.Min(10, score));

            // PSX BUY gate
            if (relVol < 0.75 && score < 5.0)
            {
                score = Math.Min(score, 1.5);
                reasons.Add("BUY gated: volume too low vs average");
            }

            var (action, confidence) = Decide(score);

            // Pattern breakout level (if any)
            double? breakoutLevel = patternMatches
                .Where(p => p.Level1.HasValue)
                .OrderByDescending(p => p.Confidence)
                .Select(p => p.Level1)
                .FirstOrDefault();

            TradePlan? plan = null;
            //if (action == "BUY" || breakoutWithVol || nearSupports.Count > 0 || nearResistances.Count > 0)
            //{
                plan = TradePlanner.BuildPlan(
                    data,
                    relVol,
                    breakoutWithVol,
                    ema20Value: Indicators.LastValid(ema20),
                    resistances: allResistances,
                    supports: allSupports,
                    breakoutLevel: breakoutLevel
                );
            //}

            PositionAdvice? advice = null;
            if (userEntryPrice.HasValue && userEntryPrice.Value > 0)
            {
                double sl = userStopLoss.HasValue && userStopLoss.Value > 0
                    ? userStopLoss.Value
                    : InferStopFromEntry(data, userEntryPrice.Value, allSupports);

                advice = TradePlanner.AdvisePosition(
                    data,
                    entryPrice: userEntryPrice.Value,
                    currentStop: sl,
                    relVol20: relVol,
                    upDownVolBal20: upDownBal,
                    obvSlope10: obvSlope,
                    vptSlope10: vptSlope,
                    ema20Slope5: ema20Slope,
                    macdHist: lastHist,
                    macdHistSlope5: histSlope
                );
            }

            var targets = SupportResistance.GetTargetsFromResistances(allResistances, referencePrice: plan?.SuggestedBuyPrice ?? lastClose, count: 3);
            RecommendationMeta Meta = new RecommendationMeta
            {
                RelativeVolume20 = relVol,
                VolumeExpansion = volExp,
                ObvSlope = obvSlope,
                VptSlope = vptSlope,
                BreakoutFromStructure = breakoutWithVol,
                BreakoutLevel = breakoutLevel
            };


            return new RecommendationResult
            {
                Symbol = symbol,
                Action = action,
                Confidence = confidence,
                Score = Math.Round(score, 2),
                Plan = plan,
                Advice = advice,
                Reasons = reasons,
                Patterns = patternsText,
                PatternMatches = patternMatches,
                Supports = nearSupports,
                Resistances = nearResistances,
                Targets = targets,
                Metrics = metrics,
                Meta = Meta
            };
        }

        private static (string action, string confidence) Decide(double score)
        {
            if (score >= 5.0) return ("BUY", "HIGH");
            if (score >= 3.0) return ("BUY", "MEDIUM");
            if (score <= -5.0) return ("AVOID", "HIGH");
            if (score <= -3.0) return ("AVOID", "MEDIUM");
            return ("WAIT", "LOW");
        }

        public static List<BuyLeg> BuildBuyLegs(
    RecommendationResult rec,
    double currentPrice)
        {
            // Pullback-only policy: legs must be <= current
            var supports = rec.Supports?
                .Where(s => s.Price < currentPrice)
                .OrderByDescending(s => s.Strength)
                .ThenByDescending(s => s.Price)
                .ToList() ?? new();

            // Grab EMA20 if available
            double ema20 = rec.Metrics.TryGetValue("ema20", out var e20) ? e20 : 0;

            // Candidate anchors (unique, descending)
            var anchors = new List<(double price, string reason)>();

            if (ema20 > 0 && ema20 < currentPrice)
                anchors.Add((ema20, "EMA20"));

            if (supports.Count > 0)
                anchors.Add((supports[0].Price, "Support1"));

            if (supports.Count > 1)
                anchors.Add((supports[1].Price, "Support2"));

            if (supports.Count > 2)
                anchors.Add((supports[2].Price, "Support3"));

            // Remove duplicates (within 0.25%)
            anchors = anchors
                .OrderByDescending(x => x.price)
                .Aggregate(new List<(double price, string reason)>(), (acc, x) =>
                {
                    if (!acc.Any(a => Math.Abs(a.price - x.price) / a.price * 100.0 <= 0.25))
                        acc.Add(x);
                    return acc;
                });

            // If nothing, return empty
            if (anchors.Count == 0)
                return new List<BuyLeg>();

            // Size allocation (PSX practical)
            int[] size = anchors.Count switch
            {
                1 => new[] { 100 },
                2 => new[] { 55, 45 },
                _ => new[] { 40, 35, 25 }
            };

            // Range padding: tighter near EMA20/support
            // (no fixed buffer; small elasticity only)
            const double padLow = 0.8;
            const double padHigh = 0.4;

            var legs = new List<BuyLeg>();
            for (int i = 0; i < Math.Min(anchors.Count, 3); i++)
            {
                var anchor = anchors[i].price;

                // never place a buy above current price
                if (anchor >= currentPrice)
                    continue;

                var min = anchor * (1 - padLow / 100.0);
                var max = Math.Min(anchor * (1 + padHigh / 100.0), currentPrice);

                legs.Add(new BuyLeg
                {
                    Priority = i + 1,
                    Price = Math.Round(anchor, 2),
                    Min = Math.Round(min, 2),
                    Max = Math.Round(max, 2),
                    SizePct = size[i],
                    Reason = anchors[i].reason
                });
            }

            return legs;
        }


        private static double InferStopFromEntry(IReadOnlyList<EodPoint> data, double entryPrice, IReadOnlyList<LevelPoint> supports)
        {
            // Prefer nearest strong support below entry, else swing low.
            var s = supports
                .Where(x => x.Price < entryPrice)
                .OrderByDescending(x => x.Strength)
                .ThenByDescending(x => x.Price)
                .FirstOrDefault();

            if (s != null && s.Price > 0)
                return Math.Round(s.Price * 0.993, 2); // buffer under support

            var low = data.Select(x => x.Low).ToArray();
            int from = Math.Max(0, low.Length - 30);
            double swingLow = low.Skip(from).Min();
            var stop = swingLow * 0.993;

            double maxRiskStop = entryPrice * 0.92;
            return Math.Round(Math.Max(stop, maxRiskStop), 2);
        }
    }
}
