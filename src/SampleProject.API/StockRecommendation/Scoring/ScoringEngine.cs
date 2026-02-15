
using Newtonsoft.Json;
using SampleProject.API.StockRecommendation;

using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class ScoringEngine
{
    public static ScoreBreakdown Score(
        RecommendationResult rec,
        IReadOnlyList<EodPoint> eodData,
        double currentPrice,
        double buyMin,
        double buyMax,
        double stopLoss,
        List<double> targets,
        string intradayDecision,
        bool intradayDistribution,
        bool intradayAbsorption,
        MarketRegime market,
        SectorHealth sector,
        //FundamentalSnapshot fundamentals,
        ScoringConfig? cfg = null)
    {
        cfg ??= ScoringConfig.Default;

        // ---------------------------
        // STEP 1 — TECHNICAL ENTRY QUALITY (0–40)
        // ---------------------------
        var (entryQuality, entryNote) = EntryQualityScorer.Score(
            currentPrice, buyMin, buyMax, stopLoss, targets, rec.Supports, rec.Resistances, cfg);

        // ---------------------------
        // STEP 2 — VOLUME & MOMENTUM (0–25)
        // ---------------------------
        var (volMom, volNote) = VolumeMomentumScorer.Score(rec);

        // ---------------------------
        // STEP 3 — TREND STRUCTURE (0–15)
        // ---------------------------
        var (trendStruct, trendNote) = TrendStructureScorer.Score(rec);

        // ---------------------------
        // STEP 4 — INTRADAY TIMING (−15..+10)
        // ---------------------------
        var (intraday, intraNote) = IntradayTimingScorer.Score(
            intradayDecision, currentPrice, buyMin, buyMax, intradayDistribution, intradayAbsorption, cfg);

        // ---------------------------
        // STEP 7 — FUNDAMENTAL (−20..+10)
        // ---------------------------
        //var (fundAdj, fundNote) = FundamentalScorer.Score(fundamentals, cfg);

        // Peak penalty (near strong resistance)
        int peakPenalty = PeakPenaltyScorer.Score(currentPrice, rec.Resistances, cfg);

        // Raw sum (without multipliers)
        int raw = entryQuality + volMom + trendStruct + intraday /*+ fundAdj*/ - peakPenalty;

        // ---------------------------
        // STEP 5 — MARKET REGIME MULTIPLIER (×0.65 – ×1.0)
        // ---------------------------
        double marketMult = MarketRegimeScorer.Multiplier(market, cfg);

        // ---------------------------
        // STEP 6 — SECTOR HEALTH MULTIPLIER (×0.85 – ×1.05)
        // ---------------------------
        double sectorMult = SectorHealthScorer.Multiplier(sector, cfg);

        int finalScore = (int)Math.Round(raw * marketMult * sectorMult);

        finalScore = Math.Clamp(finalScore, 0, 100);

        var notes = new
        {
            entry = entryNote,
            volume = volNote,
            trend = trendNote,
            intraday = intraNote,
            //fundamentals = fundNote,
            peakPenalty,
            market = market,
            sector = sector
        };

        return new ScoreBreakdown(
            entryQuality, volMom, trendStruct, intraday, marketMult, sectorMult, peakPenalty, raw, finalScore,
            JsonConvert.SerializeObject(notes)
        );
    }
}
