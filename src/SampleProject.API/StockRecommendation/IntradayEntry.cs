using System;
using System.Collections.Generic;
using System.Linq;

// ===============================
// MODELS (intraday)
// ===============================
public sealed record MinutePoint(DateTimeOffset Time, double Price, double Volume);

public class IntradaySellResult
{
    public string Action { get; set; } = "HOLD";
    public double? SellPrice { get; set; }
    public double? NewStopLoss { get; set; }
    public string Reason { get; set; } = "";
}

public sealed record IntradayEntryResult
{
    public string Decision { get; init; } = "WAIT"; // ENTER_NOW / WAIT_PULLBACK / WAIT_BREAKOUT / AVOID_TODAY
    public double? EntryNowPrice { get; init; }
    public double? SuggestedTrigger { get; init; }  // e.g. breakout trigger
    public double Vwap { get; init; }
    public double RelVol5 { get; init; }           // last 5-min volume / avg 5-min volume today
    public double RelVol20 { get; init; }          // last 20-min volume / avg 20-min volume today
    public double PriceVsVwapPct { get; init; }
    public double Momentum5Pct { get; init; }      // last 5-min price momentum
    public List<string> Reasons { get; init; } = new();
}
public static class IntradayExit
{
    public static IntradaySellResult Evaluate(
        double currentPrice,
        double entryPrice,
        double stopLoss,
        double vwap,
        List<double> targets,
        List<double> resistances,
        List<MinutePoint> mins // your parsed intraday bars
    )
    {
        // 1️⃣ HARD STOP LOSS
        if (currentPrice <= stopLoss)
        {
            return new IntradaySellResult
            {
                Action = "SELL_NOW",
                SellPrice = currentPrice,
                Reason = "Stop-loss breached. Capital protection."
            };
        }

        // 2️⃣ DISTRIBUTION CHECK
        double avgVol = mins.Average(x => x.Volume);

        int distBars = 0;
        for (int i = mins.Count - 5; i < mins.Count; i++)
        {
            if (i <= 0) continue;

            bool priceDown = mins[i].Price < mins[i - 1].Price;
            bool highVol = mins[i].Volume > avgVol * 1.1;

            if (priceDown && highVol)
                distBars++;
        }

        bool distribution = distBars >= 3;

        if (distribution && currentPrice < vwap)
        {
            return new IntradaySellResult
            {
                Action = "SELL_NOW",
                SellPrice = currentPrice,
                Reason = "Intraday distribution + VWAP breakdown."
            };
        }

        // 3️⃣ TARGET / RESISTANCE REACTION
        double? nearestResistance =
            resistances?.Where(r => r > currentPrice).OrderBy(r => r).FirstOrDefault();

        double? target1 = targets != null && targets.Count > 0 ? targets[0] : null;

        double reactionLevel =
            target1.HasValue && nearestResistance.HasValue
                ? Math.Min(target1.Value, nearestResistance.Value)
                : target1 ?? nearestResistance ?? 0;

        if (reactionLevel > 0 && currentPrice >= reactionLevel * 0.995)
        {
            if (distribution)
            {
                return new IntradaySellResult
                {
                    Action = "PARTIAL_SELL",
                    SellPrice = currentPrice,
                    Reason = "Price reacting at resistance/target with selling pressure."
                };
            }
        }

        // 4️⃣ TRAILING STOP (trend intact)
        // 4️⃣ TRAILING STOP (trend intact) + optional partial sell (20–25%)
        if (currentPrice > vwap)
        {
            // Trailing stop: tighten below VWAP (or keep existing if already tighter)
            double trail = Math.Max(stopLoss, vwap * 0.997); // 0.3% below VWAP
            trail = Math.Round(trail, 2);
            bool nearResistance = nearestResistance.HasValue && currentPrice >= nearestResistance.Value * 0.995;

            // Stretch measure: last price is far above VWAP
            double stretchPct = ((currentPrice - vwap) / vwap) * 100.0;
            bool stretched = stretchPct >= 1.2; // tune for PSX; 1.0–1.5 works

            bool doPartialSell = stretched || nearResistance || distribution;

            return new IntradaySellResult
            {
                Action = "TRAIL_STOP",
                NewStopLoss = trail,
                SellPrice = doPartialSell ? currentPrice : null, // sell at/near market
                Reason = doPartialSell
                    ? $"Trail stop tightened to {trail:0.##}. Partial sell 25% recommended (stretched={stretchPct:0.00}%, nearRes={nearestResistance?.ToString("0.##") ?? "N/A"}, distribution={distribution})."
                    : $"Trail stop tightened to {trail:0.##}. Hold remainder (price above VWAP)."
            };
        }


        // 5️⃣ DEFAULT HOLD
        return new IntradaySellResult
        {
            Action = "HOLD",
            Reason = "No sell condition met. Hold position."
        };
    }
    
    // Advanced exit guidance:
    // - If distribution + below VWAP => SELL_NOW (capital protection)
    // - If near Resistance1 => PARTIAL_SELL_R1 (20-25%)
    // - If near Resistance2 => PARTIAL_SELL_R2 (additional 20-25%) + move stop to breakeven
    // - If price runs above VWAP and no sell trigger => HOLD / TRAIL_STOP suggestion
    public static IntradaySellResult EvaluateAdvanced(
        double currentPrice,
        double entryPrice,
        double stopLoss,
        double vwap,
        List<double> targets,
        List<double> resistances,
        bool distribution)
    {
        // 1) Hard stop
        if (currentPrice <= stopLoss)
        {
            return new IntradaySellResult
            {
                Action = "SELL_NOW",
                SellPrice = currentPrice,
                Reason = "Stop-loss breached. Capital protection."
            };
        }

        // 2) Distribution warning
        if (distribution && currentPrice < vwap)
        {
            return new IntradaySellResult
            {
                Action = "SELL_NOW",
                SellPrice = currentPrice,
                Reason = "Intraday distribution + below VWAP."
            };
        }

        // 3) Partial sells at resistances (use nearest above current)
        var r = (resistances ?? new List<double>()).Where(x => x > currentPrice).OrderBy(x => x).ToList();
        double? r1 = r.Count > 0 ? r[0] : null;
        double? r2 = r.Count > 1 ? r[1] : null;

        // band: within 0.6% of resistance
        bool nearR1 = r1.HasValue && Math.Abs(r1.Value - currentPrice) / currentPrice * 100.0 <= 0.6;
        bool nearR2 = r2.HasValue && Math.Abs(r2.Value - currentPrice) / currentPrice * 100.0 <= 0.6;

        if (nearR2)
        {
            // 2nd partial sell + breakeven stop
            return new IntradaySellResult
            {
                Action = "PARTIAL_SELL_R2",
                SellPrice = r2.Value,  // place limit near R2
                NewStopLoss = Math.Max(stopLoss, entryPrice), // breakeven stop rule
                Reason = "Near Resistance-2. Take partial profit and move stop to breakeven."
            };
        }

        if (nearR1)
        {
            return new IntradaySellResult
            {
                Action = "PARTIAL_SELL_R1",
                SellPrice = r1.Value, // place limit near R1
                Reason = "Near Resistance-1. Take partial profit (20-25%)."
            };
        }

        // 4) Trail stop suggestion: if above VWAP and moving up, tighten stop slightly
        if (currentPrice > vwap)
        {
            double trail = currentPrice * 0.985; // 1.5% trailing (tweakable)
            return new IntradaySellResult
            {
                Action = "TRAIL_STOP",
                SellPrice = r1, // optional: set sell limit near nearest resistance
                NewStopLoss = Math.Max(stopLoss, Math.Min(trail, currentPrice * 0.99)),
                Reason = "Above VWAP. Trail stop and consider partial sell near next resistance."
            };
        }

        return new IntradaySellResult
        {
            Action = "HOLD",
            Reason = "No intraday exit signal."
        };
    }

}


public static class IntradayEntry
{
    // -------------------------------
    // PARSER
    // minuteRows format: [epochSeconds, price, volume]
    // -------------------------------
    public static List<MinutePoint> ParseMinutes(IReadOnlyList<IReadOnlyList<double>> minuteRows)
    {
        var list = new List<MinutePoint>(minuteRows.Count);

        foreach (var r in minuteRows)
        {
            if (r.Count < 3) continue;

            var epoch = (long)r[0];
            var price = r[1];
            var vol = r[2];

            // Some feeds send duplicate timestamps; we still accept them.
            var dt = DateTimeOffset.FromUnixTimeSeconds(epoch);
            list.Add(new MinutePoint(dt, price, vol));
        }

        // sort by time, then aggregate duplicates (same timestamp) to avoid double counting
        return list
            .OrderBy(x => x.Time)
            .GroupBy(x => x.Time)
            .Select(g => new MinutePoint(g.Key, g.Last().Price, g.Sum(x => x.Volume)))
            .ToList();
    }

    // -------------------------------
    // MAIN: Decide whether to ENTER NOW or WAIT based on intraday micro-structure.
    // This should be called ONLY if EOD engine says BUY/MEDIUM/HIGH or trend bullish.
    // -------------------------------
    public static IntradayEntryResult EvaluateEntryNow(
        string eodAction,            // rec.Action from EOD: BUY / WAIT / AVOID
        string eodTrend,             // your derived Trend: Extreme Bullish/Bullish/Breakout/Sideline/...
        double eodBuyMin,            // your computed buy range min
        double eodBuyMax,            // your computed buy range max
        List<MinutePoint> mins)
    {
        var res = new IntradayEntryResult();
        if (mins == null || mins.Count < 30)
        {
            return res with
            {
                Decision = "WAIT",
                Reasons = new List<string> { "Not enough 1-minute data (need at least ~30 minutes)." }
            };
        }

        var price = mins.Select(x => x.Price).ToArray();
        var vol = mins.Select(x => x.Volume).ToArray();

        double lastPrice = price[^1];

        // If EOD says avoid, do not enter intraday (PSX saves you from noise).
        if (string.Equals(eodAction, "AVOID", StringComparison.OrdinalIgnoreCase))
        {
            return res with
            {
                Decision = "AVOID_TODAY",
                EntryNowPrice = null,
                Reasons = new List<string> { "EOD engine says AVOID; intraday entries are ignored." }
            };
        }

        // ===== VWAP (intraday) =====
        // With minute bars we don't have OHLC; treat price as close/last.
        double cumPV = 0, cumV = 0;
        for (int i = 0; i < mins.Count; i++)
        {
            cumPV += price[i] * vol[i];
            cumV += vol[i];
        }
        double vwap = cumV > 0 ? (cumPV / cumV) : lastPrice;

        // ===== Relative Volume (today only) =====
        double relVol5 = RelVol(vol, window: 5);
        double relVol20 = RelVol(vol, window: 20);

        // ===== Momentum =====
        double mom5 = MomentumPct(price, 5);
        double priceVsVwapPct = (lastPrice - vwap) / Math.Max(1e-9, vwap) * 100.0;

        // ===== Micro-breakout (opening range / last 30 mins range) =====
        // PSX: “entry now” is best when breakout + volume spike + above VWAP
        double last30High = price.Skip(Math.Max(0, price.Length - 30)).Max();
        double last30Low = price.Skip(Math.Max(0, price.Length - 30)).Min();
        double range30 = Math.Max(1e-9, last30High - last30Low);

        bool microBreakout = lastPrice >= (last30High - 0.05 * range30); // near top of range
        bool microBreakdown = lastPrice <= (last30Low + 0.05 * range30);

        var reasons = new List<string>();

        // ===== Gate 1: Is price in buy zone? =====
        bool inBuyZone = lastPrice >= eodBuyMin && lastPrice <= eodBuyMax;

        // ===== Gate 2: Volume confirms? (PSX main game) =====
        // Use relaxed threshold; you can tune.
        bool volGood = relVol5 >= 1.15 || relVol20 >= 1.10;

        // ===== Gate 3: Trend alignment =====
        bool bullishTrend =
            eodTrend == "Extreme Bullish" ||
            eodTrend == "Bullish" ||
            eodTrend == "Breakout";

        // ===== Gate 4: Price above VWAP (buyers in control intraday) =====
        bool aboveVwap = lastPrice >= vwap;

        // ===== Decision rules =====
        // ENTER_NOW:
        // - bullish trend
        // - volume confirms
        // - above VWAP
        // - either in buy zone (pullback entry) OR micro-breakout (momentum entry)
        //
        // WAIT_PULLBACK:
        // - bullish trend but price extended above buy max OR below VWAP without volume confirmation
        //
        // WAIT_BREAKOUT:
        // - bullish trend, price consolidating near range high but volume not yet good
        //
        // AVOID_TODAY:
        // - breakdown with heavy volume (intraday distribution)

        if (microBreakdown && (relVol5 >= 1.30 || relVol20 >= 1.25) && !aboveVwap)
        {
            reasons.Add("Intraday breakdown with strong volume (distribution).");
            reasons.Add($"RelVol5={relVol5:F2}, RelVol20={relVol20:F2}, VWAP={vwap:F2}");
            return res with
            {
                Decision = "AVOID_TODAY",
                EntryNowPrice = null,
                Vwap = Round2(vwap),
                RelVol5 = Round2(relVol5),
                RelVol20 = Round2(relVol20),
                PriceVsVwapPct = Round2(priceVsVwapPct),
                Momentum5Pct = Round2(mom5),
                Reasons = reasons
            };
        }

        // Strong “enter now” conditions
        bool enterNow =
            bullishTrend &&
            volGood &&
            aboveVwap &&
            (inBuyZone || (microBreakout && mom5 >= 0));

        if (enterNow)
        {
            reasons.Add("Entry NOW: bullish intraday control (price above VWAP) + volume confirmation.");
            if (inBuyZone) reasons.Add("Price is inside EOD buy range (pullback entry).");
            if (microBreakout) reasons.Add("Micro-breakout near 30-min range high.");
            reasons.Add($"RelVol5={relVol5:F2}, RelVol20={relVol20:F2}, VWAP={vwap:F2}");
            return res with
            {
                Decision = "ENTER_NOW",
                EntryNowPrice = Round2(lastPrice),
                SuggestedTrigger = null,
                Vwap = Round2(vwap),
                RelVol5 = Round2(relVol5),
                RelVol20 = Round2(relVol20),
                PriceVsVwapPct = Round2(priceVsVwapPct),
                Momentum5Pct = Round2(mom5),
                Reasons = reasons
            };
        }

        // If price is above buy max (extended), wait for pullback to VWAP or buy max
        if (bullishTrend && lastPrice > eodBuyMax)
        {
            reasons.Add("Wait pullback: price is above EOD buy range (extended).");
            reasons.Add("Prefer entry near VWAP or back inside buy range with volume drying then re-expanding.");
            return res with
            {
                Decision = "WAIT_PULLBACK",
                SuggestedTrigger = Round2(Math.Max(vwap, eodBuyMax)),
                Vwap = Round2(vwap),
                RelVol5 = Round2(relVol5),
                RelVol20 = Round2(relVol20),
                PriceVsVwapPct = Round2(priceVsVwapPct),
                Momentum5Pct = Round2(mom5),
                Reasons = reasons
            };
        }

        // If consolidating near high but volume not good yet: wait breakout trigger
        if (bullishTrend && microBreakout && !volGood)
        {
            reasons.Add("Wait breakout: near range high but volume not confirming yet.");
            double trigger = last30High; // breakout trigger
            return res with
            {
                Decision = "WAIT_BREAKOUT",
                SuggestedTrigger = Round2(trigger),
                Vwap = Round2(vwap),
                RelVol5 = Round2(relVol5),
                RelVol20 = Round2(relVol20),
                PriceVsVwapPct = Round2(priceVsVwapPct),
                Momentum5Pct = Round2(mom5),
                Reasons = reasons
            };
        }

        // Default wait
        reasons.Add("No clean intraday entry right now; wait for volume+VWAP alignment.");
        return res with
        {
            Decision = "WAIT",
            Vwap = Round2(vwap),
            RelVol5 = Round2(relVol5),
            RelVol20 = Round2(relVol20),
            PriceVsVwapPct = Round2(priceVsVwapPct),
            Momentum5Pct = Round2(mom5),
            Reasons = reasons
        };

       
    }

    private static double RelVol(double[] vol, int window)
    {
        if (vol.Length < window * 3) return 1.0;

        double last = vol.Skip(vol.Length - window).Sum();
        // Avg window volume over the day (rolling windows)
        int windows = vol.Length / window;
        double avg = 0;
        for (int w = 0; w < windows; w++)
        {
            avg += vol.Skip(w * window).Take(window).Sum();
        }
        avg /= Math.Max(1, windows);

        return avg > 0 ? (last / avg) : 1.0;
    }

    private static double MomentumPct(double[] price, int minutes)
    {
        if (price.Length <= minutes) return 0;

        int lastIndex = price.Length - 1;
        int prevIndex = lastIndex - minutes;

        if (prevIndex < 0) return 0;

        double prev = price[prevIndex];
        if (prev <= 0) return 0;

        return (price[lastIndex] - prev) / prev * 100.0;
    }


    private static double Round2(double x) => Math.Round(x, 2);
}


