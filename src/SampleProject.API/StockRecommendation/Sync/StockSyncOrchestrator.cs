
using Dapper;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using SampleProject.API.StockRecommendation;
using SampleProject.API.StockRecommendation.Analysis;
using SampleProject.API.StockRecommendation.Api;
using SampleProject.API.StockRecommendation.Scoring;

namespace SampleProject.API.StockRecommendation.Sync;

public static class StockSyncOrchestrator
{
    // -----------------------------
    // EOD sync: compute + persist everything needed for intraday-only sync later
    // -----------------------------
    public static async Task<dynamic?> BuildEodComputedRowAsync(
        dynamic stock,
        PsxDpsClient dps,
        KhistocksClient khi,
        SarmaayaClient sar,
        ScoringConfig? cfg = null,
        string? sectorJsonOld = null)
    {
        cfg ??= ScoringConfig.Default;

        string symbol = stock.Symbol;
        string? sectorId = SectorJson.GetId(stock.Sector);

        // 1) EOD data
        var eodData = await dps.GetEod(symbol);
        if (eodData.Count == 0) return null;

        double currentPrice = eodData[^1].Close;

        double? userEntryPrice = stock.BuyRangeMax != null ? (double?)stock.BuyRangeMax : null;
        double? userStop = stock.StopLoss != null ? (double?)stock.StopLoss : null;

        RecommendationResult rec = StockRecommender.Evaluate(symbol, eodData, userEntryPrice, userStop);
        var legs = StockRecommender.BuildBuyLegs(rec, currentPrice: currentPrice);
        rec.Plan ??= new TradePlan();
        rec.Plan.BuyLegs = legs;

        // Backward compatibility: keep single SuggestedBuyPrice
        if (legs.Count > 0)
            rec.Plan.SuggestedBuyPrice = legs[0].Price;

        // Supports / Resistances
        var (allSupports, allResistances) = SupportResistance.GetLevels(eodData, window: 400, pivotLR: 3, minTouches: 2);
        var (nearSupports, nearResistances) = SupportResistance.GetNearestLevels(allSupports, allResistances, referencePrice: currentPrice, maxEach: 6);
        rec.Supports = nearSupports;
        rec.Resistances = nearResistances;

        // -------------------------------
        // BUY RANGE (PSX FINAL POLICY)
        // -------------------------------
        double buyMin = 0, buyMax = 0;
        string buyRemark = "";

        if (rec.Plan != null)
        {
            double current = currentPrice;
            double entryAnchor = rec.Plan.SuggestedBuyPrice;

            bool strongMomentum =
                rec.Meta?.RelativeVolume20 >= 1.8 &&
                rec.Meta?.VolumeExpansion >= 1.2 &&
                rec.Meta?.ObvSlope > 0 &&
                rec.Meta?.VptSlope > 0 &&
                rec.Meta?.BreakoutFromStructure == true &&
                rec.Meta?.ClosesAboveBreakout >= 2;

            if (strongMomentum && (rec.Meta?.BreakoutLevel.HasValue ?? false))
            {
                entryAnchor = rec.Meta?.BreakoutLevel ?? entryAnchor;
                buyRemark = "Strong momentum breakout. Expect time-based pullback near breakout level.";
            }
            else
            {
                buyRemark = "Wait for pullback near EMA20 or strong support.";
            }

            if (rec.Plan.BuyLegs.Count > 0)
            {
                buyMin = rec.Plan.BuyLegs.Select(x => x.Price).Min();
                buyMax = rec.Plan.BuyLegs.Select(x => x.Price).Max();
            }
            else
            {
                buyMin = rec.Plan.SuggestedBuyPrice;
                buyMax = rec.Plan.SuggestedBuyPrice;
            }

            // HARD RULE: never buy above current price
            if (buyMin >= current)
            {
                buyMin = 0;
                buyMax = 0;
                buyRemark = "Price extended. Waiting for pullback. No chasing.";
            }
            else
            {
                buyMax = Math.Min(buyMax, current);
            }
        }
        else
        {
            buyMin = 0;
            buyMax = 0;
            buyRemark = "No valid plan. Trade skipped.";
        }

        buyMin = buyMin > 0 ? Math.Round(buyMin, 2) : 0;
        buyMax = buyMax > 0 ? Math.Round(buyMax, 2) : 0;

        // -------------------------------
        // STOP LOSS (best available)
        // -------------------------------
        double stopLoss = 0;

        if (rec.Advice?.NewStopLoss != null) stopLoss = rec.Advice.NewStopLoss.Value;
        else if (rec.Plan != null) stopLoss = rec.Plan.StopLoss;
        else if (buyMin > 0) stopLoss = buyMin * 0.975;
        else stopLoss = currentPrice * 0.97;

        stopLoss = Math.Round(stopLoss, 2);

        // Targets (pattern aware)
        List<double> targets = PatternDetector.BuildPatternAwareTargets(rec, eodData, currentPrice, stopLoss);
        string? Targets = targets.Count > 0 ? string.Join(",", targets.Select(t => t.ToString("0.##"))) : null;

        // Support/Resistance strings
        string? Supports = rec.Supports?.Count > 0 ? string.Join(",", rec.Supports.Select(s => s.Price.ToString("0.##"))) : null;
        string? Resistances = rec.Resistances?.Count > 0 ? string.Join(",", rec.Resistances.Select(r => r.Price.ToString("0.##"))) : null;

        // Risk Level
        string RiskLevel =
            rec.Plan == null ? "HIGH" :
            rec.Plan.RiskPercent <= 3.0 ? "LOW" :
            rec.Plan.RiskPercent <= 6.0 ? "MEDIUM" :
            "HIGH";

        // Trend label
        string Trend = TrendLabel.From(rec);

        // Market + Sector + Fundamentals (for multipliers/adjustment)
        MarketRegime marketRegime = MarketRegime.Unknown;
        SectorHealth sectorHealth = SectorHealth.Unknown;
        //FundamentalSnapshot fundamentals = new();

        try
        {
            var kse = await sar.GetKse100History(365);
            marketRegime = MarketRegimeResolver.FromKse100History(kse);

            if (!string.IsNullOrWhiteSpace(sectorId))
            {
                var secChart = await sar.GetSectorChart(sectorId);
                sectorHealth = SectorHealthResolver.FromSectorChart(secChart);
            }

            var fin = await khi.GetFinancialDataBr(symbol);

            // Prefer Sarmaaya quarterly income-statement (EPS/Revenue/NetIncome)
            // Fallback to Khistocks getcompeps if ISIN is missing or endpoint fails.
            //JObject? incomeQtr = null;
            //try
            //{
            //    string? isin =
            //        (stock.ISIN as string) ??
            //        (stock.Isin as string) ??
            //        (stock.isin as string);

            //    if (!string.IsNullOrWhiteSpace(isin))
            //        incomeQtr = await sar.GetIncomeStatementQtr(isin);
            //}
            //catch { /* ignore */ }

            //if (incomeQtr != null)
            //{
            //    fundamentals = FundamentalAnalyzer.Build(fin, incomeQtr);
            //}
            //else
            //{
                //var eps = await khi.GetEps(symbol);
                //fundamentals = FundamentalAnalyzer.Build(fin, eps);
            //}
        }
        catch
        {
            // keep defaults; we never want to crash sync
        }
        // Intraday (optional on EOD run)
        string intradayDecision = "";
        bool intradayDistribution = false;
        bool intradayAbsorption = false;

        try
        {
            var intrData = await dps.GetIntradayData(symbol);
            if (intrData != null && intrData.Count > 0)
            {
                var mins = IntradayEntry.ParseMinutes(intrData);
                var intr = IntradayEntry.EvaluateEntryNow(rec.Action, Trend, buyMin, buyMax, mins);
                intradayDecision = intr.Decision;

                intradayDistribution = IntradayEntrySignals.IsDistribution(mins, lookback: 5);
                intradayAbsorption = IntradayEntrySignals.IsAbsorption(mins, lookback: 5);
            }
        }
        catch { }

        // Score breakdown using the new 7-step flow
        var breakdown = ScoringEngine.Score(
            rec, eodData, currentPrice, buyMin, buyMax, stopLoss, targets,
            intradayDecision,
            intradayDistribution,
            intradayAbsorption,
            marketRegime,
            sectorHealth,
            //fundamentals,
            cfg
        );

        // Status
        string Status = (targets.Count > 0 && currentPrice >= targets[0]) ? "Target Hit"
                      : (rec.Action == "AVOID" ? "Expired" : "Active");

        // Description (keep old)
        string Description = string.Join(" | ", rec.Reasons);

        // Store meta + breakdown as JSON (single field)
        var metaPayload = new
        {
            buyRemark,
            meta = rec.Meta,
            //fundamentals,
            marketRegime,
            sectorHealth,
            breakdown
        };

        var sectorRes = SectorConfidence.ComputeMultiplier(
            previousSectorJson: sectorJsonOld,
            currentSectorJson: (string?)stock.Sector
        );
        int confidenceFinal = breakdown.FinalScore;
        //confidenceFinal = Math.Max(0, Math.Min(100, confidenceFinal));
        string ScoreNotes = JsonConvert.SerializeObject(metaPayload);

        return new
        {
            CreatedAt = stock.CreatedAt,
            CreatedBy = stock.CreatedBy,
            UpdatedBy = stock.UpdatedBy,
            Symbol = stock.Symbol,
            UserId = stock.UserId,
            Type = stock.Type,
            StopLoss = stopLoss,
            BuyRangeMin = buyMin,
            BuyRangeMax = buyMax,
            Status,
            IsPrivate = stock.IsPrivate ?? false,
            Description,
            Targets,
            Supports,
            Resistances,
            Reasoning = stock.Reasoning,
            Timeframe = stock.Timeframe ?? "D",
            RiskLevel,
            Confidence = confidenceFinal,
            ScoreNotes,
            LikesCount = stock.LikesCount ?? 0,
            ViewsCount = stock.ViewsCount ?? 0,
            ExpiresAt = stock.ExpiresAt,
            CompletedAt = stock.CompletedAt,
            ActualExitPrice = stock.ActualExitPrice,
            ProfitLoss = stock.ProfitLoss,
            Trend,
            Sector = stock.Sector,
            ClosingPrice = (decimal)currentPrice,
            WasProfit = stock.WasProfit,
            ClosingNotes = stock.ClosingNotes,
            ClosedAt = stock.ClosedAt,
            IsAdminLiked = stock.IsAdminLiked ?? false,
            Likes = stock.Likes ?? 0,
            ImageURL = stock.ImageURL,
            Price = (decimal)currentPrice,
            ChangePercentage = Math.Abs((currentPrice - buyMax) / buyMax) * 100,
            PriceJSON = string.Join(',', (rec.Plan?.BuyLegs ?? new List<BuyLeg>())?.Select(x => x.Price))
        };
    }

    // -----------------------------
    // Intraday-only sync: no EOD calls, only intraday endpoint and updates existing rows.
    // Uses stored Supports/Resistances/StopLoss/BuyRange
    // -----------------------------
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

        // Read stored fields
        double buyMin = stock.BuyRangeMin != null ? (double)stock.BuyRangeMin : 0;
        double buyMax = stock.BuyRangeMax != null ? (double)stock.BuyRangeMax : 0;
        double stop = stock.StopLoss != null ? (double)stock.StopLoss : current * 0.97;

        string trend = stock.Trend ?? "WAIT";
        string action = stock.Type ?? "HOLD";

        // Parse resistances from stored csv
        List<double> resistances = ParseCsvDoubles((string?)stock.Resistances);
        List<double> targets = ParseCsvDoubles((string?)stock.Targets);

        // Entry decision (intraday)
        var entry = IntradayEntry.EvaluateEntryNow(action, trend, buyMin, buyMax, mins);

        bool distribution = IntradayEntrySignals.IsDistribution(mins, lookback: 5);
        bool absorption = IntradayEntrySignals.IsAbsorption(mins, lookback: 5);

        // Advanced sell guidance (partial sells + breakeven)
        var sell = IntradayExit.EvaluateAdvanced(
            currentPrice: current,
            entryPrice: stock.ActualExitPrice != null ? (double)stock.ActualExitPrice : (buyMin + buyMax) / 2.0,
            stopLoss: stop,
            vwap: entry.Vwap,
            targets: targets,
            resistances: resistances,
            distribution: distribution
        );

        // Update stoploss if recommended
        double? newStop = sell.NewStopLoss;

        return new
        {
            Symbol = stock.Symbol,
            Price = (decimal)current,
            ClosingPrice = (decimal)current,
            ChangePercentage = 0m,
            IntradayDecision = entry.Decision,
            IntradayVwap = entry.Vwap,
            IntradayRelVol20 = entry.RelVol20,
            IntradayRelVol5 = entry.RelVol5,
            IntradayNotes = string.Join(" | ", entry.Reasons),
            IntradayDistribution = distribution,
            IntradayAbsorption = absorption,
            IntradaySellAction = sell.Action,
            IntradaySellPrice = sell.SellPrice,
            StopLoss = newStop ?? stop
        };
    }

    private static List<double> ParseCsvDoubles(string? s)
    {
        var list = new List<double>();
        if (string.IsNullOrWhiteSpace(s)) return list;

        foreach (var part in s.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(part.Trim(), out var d) && d > 0) list.Add(d);
        }
        return list;
    }
}

public static class TrendLabel
{
    public static string From(RecommendationResult rec)
    {
        bool breakoutWithVolume = rec.Metrics.TryGetValue("breakoutWithVol", out var brk) && brk == 1;

        if (breakoutWithVolume) return "Breakout";
        if (rec.Score >= 7) return "Extreme Bullish";
        if (rec.Score >= 4) return "Bullish";
        if (rec.Score > -2) return "Sideline";
        if (rec.Score > -5) return "Bearish";
        return "Extreme Bearish";
    }
}
