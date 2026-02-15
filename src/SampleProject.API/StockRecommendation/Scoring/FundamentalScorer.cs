using SampleProject.API.StockRecommendation;
using System;
using System.Text;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class FundamentalScorer
{
    /// <summary>
    /// Tuned fundamentals score for "confidence to buy/sell".
    /// Philosophy:
    /// - Cash + balance sheet health drives confidence (survivability).
    /// - Quarterly momentum (EPS/Revenue) helps timing, but is treated as secondary.
    /// - Penalize deteriorating leverage/liquidity/profitability hard.
    /// Score is clamped to cfg.FundamentalMin..cfg.FundamentalMax.
    /// </summary>
    public static (int Score, string Note) Score(FundamentalSnapshot f, ScoringConfig cfg)
    {
        if (f == null || !f.HasData)
            return (0, "no fundamentals");

        int s = 0;
        var note = new StringBuilder();

        // ---- Cash survivability (big weight)
        if (f.OperatingCashFlowPositive == true) { s += 3; note.Append("ocf+ "); }
        else if (f.OperatingCashFlowPositive == false) { s -= 6; note.Append("ocf- "); }

        // ---- Leverage + trend
        if (f.DebtToEquity.HasValue)
        {
            var d = f.DebtToEquity.Value;
            if (d < 1.2) { s += 2; note.Append("d/e ok "); }
            else if (d <= 2.0) { s -= 3; note.Append("d/e mid "); }
            else { s -= 6; note.Append("d/e high "); }

            if (f.DebtToEquityPrev.HasValue && f.DebtToEquityPrev.Value > 1e-9)
            {
                var prev = f.DebtToEquityPrev.Value;
                var pct = ((d - prev) / Math.Abs(prev)) * 100.0;
                if (pct > 10) { s -= 4; note.Append("d/e↑ "); }
                else if (pct < -10) { s += 1; note.Append("d/e↓ "); }
            }
        }

        // ---- Liquidity + trend
        if (f.CurrentRatio.HasValue)
        {
            var cr = f.CurrentRatio.Value;
            if (cr >= 1.5) { s += 2; note.Append("cr strong "); }
            else if (cr >= 1.2) { s += 1; note.Append("cr ok "); }
            else if (cr < 0.8) { s -= 7; note.Append("cr weak "); }
            else if (cr < 1.0) { s -= 5; note.Append("cr low "); }

            if (f.CurrentRatioPrev.HasValue && f.CurrentRatioPrev.Value > 1e-9)
            {
                var prev = f.CurrentRatioPrev.Value;
                var pct = ((cr - prev) / Math.Abs(prev)) * 100.0;
                if (pct < -15) { s -= 2; note.Append("cr↓ "); }
            }
        }

        // ---- Profitability (quality)
        if (f.ROE.HasValue)
        {
            var roe = f.ROE.Value;
            if (roe >= 15) { s += 2; note.Append("roe high "); }
            else if (roe >= 10) { s += 1; note.Append("roe ok "); }
            else if (roe < 5) { s -= 5; note.Append("roe weak "); }
            else if (roe < 8) { s -= 3; note.Append("roe low "); }

            if (f.ROEPrev.HasValue && Math.Abs(f.ROEPrev.Value) > 1e-9)
            {
                var prev = f.ROEPrev.Value;
                var pct = ((roe - prev) / Math.Abs(prev)) * 100.0;
                if (pct < -20) { s -= 2; note.Append("roe↓ "); }
            }
        }

        if (f.NetMargin.HasValue)
        {
            var m = f.NetMargin.Value; // %
            if (m >= 10) { s += 1; note.Append("marg ok "); }
            else if (m < 0) { s -= 5; note.Append("marg- "); }
            else if (m < 3) { s -= 2; note.Append("marg low "); }

            if (f.NetMarginPrev.HasValue && Math.Abs(f.NetMarginPrev.Value) > 1e-9)
            {
                var prev = f.NetMarginPrev.Value;
                var pct = ((m - prev) / Math.Abs(prev)) * 100.0;
                if (pct < -30) { s -= 2; note.Append("marg↓ "); }
            }
        }

        // ---- Quarterly timing (secondary)
        if (f.EPSChangePct.HasValue)
        {
            var eps = f.EPSChangePct.Value;
            if (eps >= 10) { s += 2; note.Append("eps↑ "); }
            else if (eps >= 0) { s += 1; note.Append("eps+ "); }
            else if (eps <= -30) { s -= 6; note.Append("eps↓↓ "); }
            else if (eps <= -10) { s -= 4; note.Append("eps↓ "); }
        }

        if (f.EarningsStable == true) { s += 2; note.Append("eps4q+ "); }
        else if (f.EarningsStable == false) { s -= 2; note.Append("eps4q? "); }

        if (f.RevenueChangePct.HasValue)
        {
            var rev = f.RevenueChangePct.Value;
            if (rev >= 5) { s += 1; note.Append("rev↑ "); }
            else if (rev <= -10) { s -= 2; note.Append("rev↓ "); }
        }

        if (f.RevenueStable == true) { s += 1; note.Append("rev stable "); }
        else if (f.RevenueStable == false) { s -= 1; note.Append("rev unstable "); }

        // Clamp
        s = Math.Clamp(s, cfg.FundamentalMin, cfg.FundamentalMax);

        // Action label (helps buy/sell confidence)
        var action = s switch
        {
            >= 6 => "BUY/HOLD (high confidence)",
            >= 2 => "HOLD/ACCUMULATE (ok confidence)",
            >= -2 => "WAIT/NEUTRAL (mixed)",
            _ => "AVOID/SELL (low confidence)"
        };

        // compact summary values
        var details = $"d/e={f.DebtToEquity:0.00}->{f.DebtToEquityPrev:0.00}, cr={f.CurrentRatio:0.00}->{f.CurrentRatioPrev:0.00}, roe={f.ROE:0.0}->{f.ROEPrev:0.0}, marg={f.NetMargin:0.0}->{f.NetMarginPrev:0.0}, epsΔ(QTR)={f.EPSChangePct:0.0}, revΔ(QTR)={f.RevenueChangePct:0.0}, ocf+={f.OperatingCashFlowPositive}";
        return (s, $"{action} | {note.ToString().Trim()} | {details}");
    }
}
