using SampleProject.API.StockRecommendation;
using System;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class FundamentalScorer
{
    public static (int Score, string Note) Score(FundamentalSnapshot f, ScoringConfig cfg)
    {
        if (f == null || !f.HasData)
            return (0, "no fundamentals");

        // Simple, strict: fundamentals act as blocker/adjustment, never signal.
        int s = 0;

        // Debt increasing is a big negative
        if (f.DebtToEquity.HasValue && f.DebtToEquityPrev.HasValue)
        {
            if (f.DebtToEquity.Value > f.DebtToEquityPrev.Value * 1.10) s -= 10;
        }

        // Healthy liquidity
        if (f.CurrentRatio.HasValue)
        {
            if (f.CurrentRatio.Value >= 1.5) s += 4;
            else if (f.CurrentRatio.Value < 1.0) s -= 5;
        }

        // Profitability
        if (f.ROE.HasValue)
        {
            if (f.ROE.Value >= 15) s += 4;
            else if (f.ROE.Value < 8) s -= 4;
        }

        // EPS YoY
        if (f.EPSYoY.HasValue)
        {
            if (f.EPSYoY.Value >= 15) s += 4;
            else if (f.EPSYoY.Value <= -10) s -= 6;
        }

        if (f.OperatingCashFlowPositive == false) s -= 6;
        if (f.EarningsStable == true) s += 2;

        s = Math.Clamp(s, cfg.FundamentalMin, cfg.FundamentalMax);
        return (s, $"d/e={f.DebtToEquity:0.00}->{f.DebtToEquityPrev:0.00}, cr={f.CurrentRatio:0.00}, roe={f.ROE:0.0}, epsYoY={f.EPSYoY:0.0}, ocf+={f.OperatingCashFlowPositive}");
    }
}
