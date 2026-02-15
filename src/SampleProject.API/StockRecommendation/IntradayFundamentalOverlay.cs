using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SampleProject.API.StockRecommendation.Analysis;
using SampleProject.API.StockRecommendation.Api;
using System;
using System.Collections.Generic;
using System.Linq;
public static class IntradayFundamentalOverlay
{


    public static async Task<dynamic?> BuildIntradayUpdateAsync(
        dynamic stock,
        PsxDpsClient dps)
    {
        string symbol = stock.Symbol;

        var intrData = await dps.GetIntradayData(symbol);
        if (intrData == null || intrData.Count == 0) return null;

        var mins = IntradayEntry.ParseMinutes(intrData);
        if (mins.Count == 0) return null;

        double current = mins[^1].Price;

        // Stored fields
        double buyMin = stock.BuyRangeMin != null ? (double)stock.BuyRangeMin : 0;
        double buyMax = stock.BuyRangeMax != null ? (double)stock.BuyRangeMax : 0;
        double stop = stock.StopLoss != null ? (double)stock.StopLoss : current * 0.97;

        string trend = stock.Trend ?? "WAIT";
        string action = stock.Type ?? "HOLD";

        // Parse resistances/targets from stored csv
        List<double> resistances = ParseCsvDoubles((string?)stock.Resistances);
        List<double> targets = ParseCsvDoubles((string?)stock.Targets);

        // Entry decision
        var entry = IntradayEntry.EvaluateEntryNow(action, trend, buyMin, buyMax, mins);

        bool distribution = IntradayEntrySignals.IsDistribution(mins, lookback: 5);
        bool absorption = IntradayEntrySignals.IsAbsorption(mins, lookback: 5);

        // Sell guidance
        var sell = IntradayExit.EvaluateAdvanced(
            currentPrice: current,
            entryPrice: stock.ActualExitPrice != null ? (double)stock.ActualExitPrice : (buyMin + buyMax) / 2.0,
            stopLoss: stop,
            vwap: entry.Vwap,
            targets: targets,
            resistances: resistances,
            distribution: distribution
        );

        // Recommended stop-loss
        double? newStop = sell.NewStopLoss;

        // ------------------------------
        // Fundamentals overlay using saved scoring JSON (no recomputation)
        // ------------------------------
        var overlay = ReadFundamentalOverlayFromScoringJson(stock);

        string finalDecision = entry.Decision;
        string finalSellAction = sell.Action;
        double? finalSellPrice = sell.SellPrice;

        var reasons = entry.Reasons;

        // Gate/tighten based on fundamentals
        if (!overlay.HasFundamentals)
        {
            if (ContainsBuy(finalDecision))
            {
                finalDecision = "WAIT";
                reasons.Add("Fundamentals missing: gating BUY -> WAIT");
            }

            // unknown fundamentals => risk tighter
            stop = Math.Max(stop, current * 0.985);
            reasons.Add("Fundamentals unknown: tightened stop");
        }
        else
        {
            if (overlay.Conclusion == "AVOID/SELL" || overlay.Conclusion == "SELL" || overlay.Conclusion == "AVOID")
            {
                if (ContainsBuy(finalDecision))
                {
                    finalDecision = "WAIT";
                    reasons.Add($"Fundamentals gate: {overlay.Conclusion} -> BUY -> WAIT");
                }

                stop = Math.Max(stop, current * 0.985);
                reasons.Add("Low fundamental confidence: tightened stop");

                // faster de-risk on distribution
                if (distribution && finalSellAction == "HOLD")
                {
                    finalSellAction = "PARTIAL_SELL";
                    finalSellPrice = current;
                    reasons.Add("Distribution + weak fundamentals: suggest PARTIAL_SELL");
                }
            }
            else if (overlay.Grade == "D")
            {
                if (ContainsBuy(finalDecision))
                {
                    finalDecision = "WAIT";
                    reasons.Add("Grade D: gating BUY -> WAIT");
                }

                stop = Math.Max(stop, current * 0.985);
                reasons.Add("Grade D: tightened stop");
            }
            else if (overlay.Grade == "C")
            {
                // Soft gate: if not in range, don’t chase
                if (ContainsBuy(finalDecision) && overlay.InRange == false)
                {
                    finalDecision = "WAIT";
                    reasons.Add("Grade C + not in range: gating BUY -> WAIT");
                }

                stop = Math.Max(stop, current * 0.99);
                reasons.Add("Grade C: slightly tightened stop");
            }
            else if (overlay.Grade == "A" || overlay.Grade == "B")
            {
                reasons.Add($"Fundamentals supportive (Grade {overlay.Grade})");

                // if absorption exists, avoid panic selling
                if (absorption && finalSellAction == "SELL")
                {
                    finalSellAction = "HOLD";
                    finalSellPrice = null;
                    reasons.Add("Absorption + strong fundamentals: avoid panic SELL");
                }
            }
        }

        // Prefer the tighter stop (overlay or sell algo)
        double finalStop = newStop ?? stop;

        // Add compact notes for UI
        if (!string.IsNullOrWhiteSpace(overlay.CompactNotes))
            reasons.Add($"Fund: {overlay.CompactNotes}");

        // Change% from actual entry if available, otherwise mid of buy range
        double entryPriceForPnL =
            stock.ActualExitPrice != null ? (double)stock.ActualExitPrice :
            (buyMin > 0 && buyMax > 0) ? (buyMin + buyMax) / 2.0 :
            current;

        decimal changePct = 0m;
        if (entryPriceForPnL > 0)
            changePct = (decimal)(((current - entryPriceForPnL) / entryPriceForPnL) * 100.0);

        return new
        {
            Symbol = stock.Symbol,
            Price = (decimal)current,
            ClosingPrice = (decimal)current,
            ChangePercentage = changePct,

            IntradayDecision = finalDecision,
            IntradayVwap = entry.Vwap,
            IntradayRelVol20 = entry.RelVol20,
            IntradayRelVol5 = entry.RelVol5,
            IntradayNotes = string.Join(" | ", reasons),

            IntradayDistribution = distribution,
            IntradayAbsorption = absorption,

            IntradaySellAction = finalSellAction,
            IntradaySellPrice = finalSellPrice,

            StopLoss = finalStop
        };
    }

    private static bool ContainsBuy(string decision)
        => !string.IsNullOrWhiteSpace(decision) &&
           decision.Contains("BUY", StringComparison.OrdinalIgnoreCase);

    // -------- Overlay reader for your JSON shape --------

    private sealed class FundamentalOverlay
    {
        public bool HasFundamentals { get; init; }
        public string? Grade { get; init; }
        public string? Conclusion { get; init; } // e.g. "AVOID/SELL"
        public bool? InRange { get; init; }
        public string? CompactNotes { get; init; }
    }

    private static FundamentalOverlay ReadFundamentalOverlayFromScoringJson(dynamic stock)
    {
        // Try common stored columns
        string? json =
            TryGetString(stock, "ScoringNotesJson") ??
            TryGetString(stock, "NotesJson") ??
            TryGetString(stock, "ScoreJson") ??
            TryGetString(stock, "ScoringJson");

        if (string.IsNullOrWhiteSpace(json))
            return new FundamentalOverlay { HasFundamentals = false };

        try
        {
            var root = JObject.Parse(json);

            var fundamentals = root["fundamentals"] as JObject;
            bool hasData = fundamentals?["HasData"]?.Value<bool>() ?? false;
            string? grade = fundamentals?["Grade"]?.Value<string>();

            var breakdown = root["breakdown"] as JObject;
            string? notesJson = breakdown?["NotesJson"]?.Value<string>();

            string? conclusion = null;
            bool? inRange = null;
            string? compact = null;

            if (!string.IsNullOrWhiteSpace(notesJson))
            {
                var j = JObject.Parse(notesJson);

                var f = j["fundamentals"]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(f))
                {
                    conclusion = ExtractConclusion(f);
                    compact = CompactFundNotes(f);
                }

                var intr = j["intraday"]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(intr))
                {
                    inRange = ExtractBoolToken(intr, "inRange");
                }
            }

            return new FundamentalOverlay
            {
                HasFundamentals = hasData,
                Grade = string.IsNullOrWhiteSpace(grade) ? null : grade.Trim().ToUpperInvariant(),
                Conclusion = conclusion,
                InRange = inRange,
                CompactNotes = compact
            };
        }
        catch
        {
            return new FundamentalOverlay { HasFundamentals = false };
        }
    }

    private static string? ExtractConclusion(string fundamentalsNote)
    {
        // "AVOID/SELL (low confidence) | ..."
        var s = fundamentalsNote.Trim();

        var pipe = s.IndexOf('|');
        if (pipe > 0) s = s.Substring(0, pipe).Trim();

        var idx = s.IndexOf(" (", StringComparison.Ordinal);
        if (idx > 0) s = s.Substring(0, idx).Trim();

        // normalize common labels
        if (s.Equals("AVOID/SELL", StringComparison.OrdinalIgnoreCase)) return "AVOID/SELL";
        if (s.Equals("BUY/HOLD", StringComparison.OrdinalIgnoreCase)) return "BUY/HOLD";
        if (s.Equals("SELL", StringComparison.OrdinalIgnoreCase)) return "SELL";
        if (s.Equals("AVOID", StringComparison.OrdinalIgnoreCase)) return "AVOID";
        if (s.Equals("HOLD", StringComparison.OrdinalIgnoreCase)) return "HOLD";

        return s;
    }

    private static bool? ExtractBoolToken(string text, string key)
    {
        // "decision=WAIT, inRange=False, dist=False, abs=False"
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var p in parts)
        {
            if (!p.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                continue;

            var val = p.Substring(key.Length + 1).Trim();
            if (bool.TryParse(val, out var b)) return b;
        }
        return null;
    }

    private static string? CompactFundNotes(string note)
    {
        var s = note.Trim();
        var pipe = s.IndexOf('|');
        if (pipe > 0) s = s.Substring(0, pipe).Trim();
        return s.Length > 120 ? s.Substring(0, 120) + "..." : s;
    }

    private static string? TryGetString(dynamic obj, string propName)
    {
        try
        {
            var pi = obj.GetType().GetProperty(propName);
            if (pi != null) return pi.GetValue(obj)?.ToString();
        }
        catch { /* ignore */ }

        try { return (string?)obj[propName]; } catch { return null; }
    }


    private static List<double> ParseCsvDoubles(string? s) => new();
}
