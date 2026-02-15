using Newtonsoft.Json.Linq;
using SampleProject.API.StockRecommendation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SampleProject.API.StockRecommendation.Analysis;

public static class FundamentalAnalyzer
{
    /// <summary>
    /// Backward compatible:
    /// - Annual ratios from khistocks financial_data_br (idx0 vs idx1)
    /// - EPS derived from getcompeps cumulative series (3m/6m/9m/Yr) -> quarter EPS
    /// </summary>
    public static FundamentalSnapshot Build(JObject? financialDataBr, JArray? epsData)
        => Build(financialDataBr, incomeStatementQtr: null, epsData: epsData);

    /// <summary>
    /// Preferred when you start using Sarmaaya income-statement QTR endpoint:
    /// - incomeStatementQtr should be the full JSON response from
    ///   /api/stocks/fundamentals/income-statement?isin=...&periodicity=QTR
    /// - EPS/Revenue/NetIncome are taken as quarter series from that endpoint
    /// </summary>
    public static FundamentalSnapshot Build(JObject? financialDataBr, JObject? incomeStatementQtr)
        => Build(financialDataBr, incomeStatementQtr: incomeStatementQtr, epsData: null);

    private static FundamentalSnapshot Build(JObject? financialDataBr, JObject? incomeStatementQtr, JArray? epsData)
    {
        var snap = new FundamentalSnapshot();

        if (financialDataBr == null && incomeStatementQtr == null && epsData == null)
            return snap;

        snap.HasData = true;

        try
        {
            // 1) Annual ratios (confidence / safety)
            var ann = BuildAnnualFromFinancialDataBr(financialDataBr);
            if (ann != null)
            {
                snap.DebtToEquity = ann.DebtToEquity;
                snap.DebtToEquityPrev = ann.DebtToEquityPrev;

                snap.CurrentRatio = ann.CurrentRatio;
                snap.CurrentRatioPrev = ann.CurrentRatioPrev;

                snap.ROE = ann.ROE;
                snap.ROEPrev = ann.ROEPrev;

                snap.NetMargin = ann.NetMargin;
                snap.NetMarginPrev = ann.NetMarginPrev;
            }

            // 2) Cash survivability (annual)
            TrySetOperatingCashFlow(financialDataBr, snap);

            // 3) Quarterly momentum & stability: EPS + Revenue + NetIncome (prefer new endpoint)
            if (!ApplyQuarterlyFromIncomeStatementQtr(incomeStatementQtr, snap))
            {
                // fallback only EPS from getcompeps
                ApplyQuarterlyEpsFromGetCompEps(snap, epsData);
            }

            // Backward compatibility: EPSYoY now represents the same % change used (quarterly)
            snap.EPSYoY = snap.EPSChangePct;

            // Lightweight grade (kept for UI/debugging)
            snap.Grade = Grade(snap);
        }
        catch
        {
            snap.HasData = true; // never crash sync
        }

        return snap;
    }

    // =====================================================================
    // Annual ratios from khistocks financial_data_br
    // =====================================================================

    private sealed class AnnualFundamentals
    {
        public double? DebtToEquity { get; set; }
        public double? DebtToEquityPrev { get; set; }
        public double? CurrentRatio { get; set; }
        public double? CurrentRatioPrev { get; set; }
        public double? ROE { get; set; }
        public double? ROEPrev { get; set; }
        public double? NetMargin { get; set; }
        public double? NetMarginPrev { get; set; }
    }

    private static AnnualFundamentals? BuildAnnualFromFinancialDataBr(JObject? financialDataBr)
    {
        if (financialDataBr == null) return null;

        var bs = financialDataBr["balance_sheet"]?["data"] as JObject;
        var isd = financialDataBr["income_statement"]?["data"] as JObject;
        var ratio = financialDataBr["ratio"]?["data"] as JObject;

        var a = new AnnualFundamentals();
        bool any = false;

        // Prefer ratio section when present
        var dte0Pct = GetAny(ratio, 0, "Debt To Equity (%)");
        var dte1Pct = GetAny(ratio, 1, "Debt To Equity (%)");
        if (dte0Pct.HasValue) { a.DebtToEquity = dte0Pct.Value / 100.0; any = true; }
        if (dte1Pct.HasValue) a.DebtToEquityPrev = dte1Pct.Value / 100.0;

        var cr0 = GetAny(ratio, 0, "Current Ratio (Times)");
        var cr1 = GetAny(ratio, 1, "Current Ratio (Times)");
        if (cr0.HasValue) { a.CurrentRatio = cr0.Value; any = true; }
        if (cr1.HasValue) a.CurrentRatioPrev = cr1.Value;

        var nm0Pct = GetAny(ratio, 0, "Net Profit Margin (%)");
        var nm1Pct = GetAny(ratio, 1, "Net Profit Margin (%)");
        if (nm0Pct.HasValue) { a.NetMargin = nm0Pct.Value; any = true; }
        if (nm1Pct.HasValue) a.NetMarginPrev = nm1Pct.Value;

        var roe0Pct = GetAny(ratio, 0, "Return on Equity (%)");
        var roe1Pct = GetAny(ratio, 1, "Return on Equity (%)");
        if (roe0Pct.HasValue) { a.ROE = roe0Pct.Value; any = true; }
        if (roe1Pct.HasValue) a.ROEPrev = roe1Pct.Value;

        // Fallback compute if missing
        if (!a.DebtToEquity.HasValue && bs != null)
        {
            a.DebtToEquity = SafeDivide(GetAny(bs, 0, "Total Liabilities"), GetAny(bs, 0, "Shareholder Equity"));
            a.DebtToEquityPrev = SafeDivide(GetAny(bs, 1, "Total Liabilities"), GetAny(bs, 1, "Shareholder Equity"));
            any = any || a.DebtToEquity.HasValue;
        }

        if (!a.CurrentRatio.HasValue && bs != null)
        {
            a.CurrentRatio = SafeDivide(GetAny(bs, 0, "Current Assets"), GetAny(bs, 0, "Total Current Liabilities"));
            a.CurrentRatioPrev = SafeDivide(GetAny(bs, 1, "Current Assets"), GetAny(bs, 1, "Total Current Liabilities"));
            any = any || a.CurrentRatio.HasValue;
        }

        if (!a.NetMargin.HasValue && isd != null)
        {
            var nm0 = SafeDivide(GetAny(isd, 0, "PAT"), GetAny(isd, 0, "Sales"));
            var nm1 = SafeDivide(GetAny(isd, 1, "PAT"), GetAny(isd, 1, "Sales"));
            a.NetMargin = nm0.HasValue ? nm0.Value * 100.0 : null;
            a.NetMarginPrev = nm1.HasValue ? nm1.Value * 100.0 : null;
            any = any || a.NetMargin.HasValue;
        }

        if (!a.ROE.HasValue && bs != null && isd != null)
        {
            var r0 = SafeDivide(GetAny(isd, 0, "PAT"), GetAny(bs, 0, "Shareholder Equity"));
            var r1 = SafeDivide(GetAny(isd, 1, "PAT"), GetAny(bs, 1, "Shareholder Equity"));
            a.ROE = r0.HasValue ? r0.Value * 100.0 : null;
            a.ROEPrev = r1.HasValue ? r1.Value * 100.0 : null;
            any = any || a.ROE.HasValue;
        }

        return any ? a : null;
    }

    private static void TrySetOperatingCashFlow(JObject? financialDataBr, FundamentalSnapshot snap)
    {
        try
        {
            var cf = financialDataBr?["cash_flow"]?["data"] as JObject;
            if (cf == null) return;
            var ocf = GetAny(cf, 0, "Operating Cash Flow");
            snap.OperatingCashFlowPositive = ocf.HasValue ? ocf.Value > 0 : (bool?)null;
        }
        catch { }
    }

    // =====================================================================
    // Quarterly from Sarmaaya income-statement QTR
    // =====================================================================

    private static bool ApplyQuarterlyFromIncomeStatementQtr(JObject? incomeStatementQtr, FundamentalSnapshot snap)
    {
        if (incomeStatementQtr == null) return false;

        var response = incomeStatementQtr["response"] as JObject;
        if (response == null) return false;

        // EPS
        var epsPoints = ReadSeries(response, "Basic EPS", fallbackKeyContains: "EPS");
        if (epsPoints.Count >= 1)
        {
            ApplyLatestPrevAndStability(epsPoints, out var cur, out var prev, out var changePct, out var stable4, stabilityDropPct: null);
            snap.EPS = cur;
            snap.EPSPrev = prev;
            snap.EPSChangePct = changePct;
            snap.EPSChangeTerm = "QTR";
            snap.EarningsStable = stable4;
        }

        // Revenue
        var revPoints = ReadSeries(response, "Revenue", fallbackKeyContains: "Revenue");
        if (revPoints.Count >= 1)
        {
            ApplyLatestPrevAndStability(revPoints, out var cur, out var prev, out var changePct, out var stable4, stabilityDropPct: 20.0);
            snap.Revenue = cur;
            snap.RevenuePrev = prev;
            snap.RevenueChangePct = changePct;
            snap.RevenueStable = stable4;
        }

        // Net Income
        var niPoints = ReadSeries(response, "Net Income", fallbackKeyContains: "Net Income");
        if (niPoints.Count >= 1)
        {
            ApplyLatestPrev(niPoints, out var cur, out var prev, out var changePct);
            snap.NetIncome = cur;
            snap.NetIncomePrev = prev;
            snap.NetIncomeChangePct = changePct;
        }

        return epsPoints.Count > 0 || revPoints.Count > 0 || niPoints.Count > 0;
    }

    private static List<(DateTime Dt, double Val)> ReadSeries(JObject response, string exactKey, string? fallbackKeyContains)
    {
        // Node shape: { metric, displayType, data:[{value,date,periodicity,...}] }
        JObject? node =
            response[exactKey] as JObject
            ?? response.Properties().FirstOrDefault(p => p.Name.Equals(exactKey, StringComparison.OrdinalIgnoreCase))?.Value as JObject;

        if (node == null && !string.IsNullOrWhiteSpace(fallbackKeyContains))
        {
            node = response.Properties()
                .FirstOrDefault(p => p.Name.IndexOf(fallbackKeyContains, StringComparison.OrdinalIgnoreCase) >= 0)?
                .Value as JObject;
        }

        var arr = node?["data"] as JArray;
        if (arr == null || arr.Count == 0) return new();

        var points = new List<(DateTime, double)>();
        foreach (var t in arr)
        {
            if (t is not JObject o) continue;

            var periodicity = (string?)o["periodicity"];
            if (!string.IsNullOrWhiteSpace(periodicity) &&
                !periodicity.Equals("QTR", StringComparison.OrdinalIgnoreCase))
                continue;

            var dt = ParseDate((string?)o["date"]);
            var v = ParseDouble(o["value"]?.ToString());
            if (dt.HasValue && v.HasValue)
                points.Add((dt.Value, v.Value));
        }

        // newest first
        return points.OrderByDescending(x => x.Item1).ToList();
    }

    private static void ApplyLatestPrev(List<(DateTime Dt, double Val)> points, out double? cur, out double? prev, out double? changePct)
    {
        cur = points.Count >= 1 ? points[0].Val : (double?)null;
        prev = points.Count >= 2 ? points[1].Val : (double?)null;

        changePct = null;
        if (cur.HasValue && prev.HasValue && Math.Abs(prev.Value) > 1e-9)
            changePct = ((cur.Value - prev.Value) / Math.Abs(prev.Value)) * 100.0;
    }

    /// <summary>
    /// stabilityDropPct:
    /// - null => stability means last 4 values > 0
    /// - otherwise => last 4 values exist AND no single step drops by more than stabilityDropPct
    /// </summary>
    private static void ApplyLatestPrevAndStability(
        List<(DateTime Dt, double Val)> points,
        out double? cur,
        out double? prev,
        out double? changePct,
        out bool? stable4,
        double? stabilityDropPct)
    {
        ApplyLatestPrev(points, out cur, out prev, out changePct);

        stable4 = null;
        if (points.Count < 4) return;

        var last4 = points.Take(4).Select(x => x.Val).ToList();

        if (stabilityDropPct == null)
        {
            stable4 = last4.All(x => x > 0);
            return;
        }

        // "stable" means: all positive and no sharp collapses between consecutive quarters
        var ok = last4.All(x => x > 0);
        if (ok)
        {
            for (int i = 0; i < 3; i++)
            {
                var from = last4[i + 1];
                var to = last4[i];
                if (Math.Abs(from) < 1e-9) continue;
                var pct = ((to - from) / Math.Abs(from)) * 100.0;
                if (pct <= -stabilityDropPct.Value) { ok = false; break; }
            }
        }
        stable4 = ok;
    }

    // =====================================================================
    // EPS fallback from old getcompeps cumulative series (3m/6m/9m/Yr)
    // =====================================================================

    private sealed record EpsRow(int Year, string Term, double Eps);
    private sealed record PeriodPoint(int Key, double Eps); // Key: year*10+quarter

    private static void ApplyQuarterlyEpsFromGetCompEps(FundamentalSnapshot snap, JArray? epsData)
    {
        if (epsData == null || epsData.Count == 0) return;

        // ParseEpsRows must preserve input order (latest first)
        var rows = ParseEpsRows(epsData);
        if (rows.Count == 0) return;

        // Latest (first element is latest according to endpoint)
        var cur = rows[0];

        snap.EPS = cur.Eps;
        snap.EPSChangeTerm = "QTR";

        // Previous (2nd latest)
        if (rows.Count >= 2)
        {
            var prev = rows[1];
            snap.EPSPrev = prev.Eps;

            if (snap.EPS.HasValue && snap.EPSPrev.HasValue && Math.Abs(snap.EPSPrev.Value) > 1e-9)
            {
                snap.EPSChangePct = ((snap.EPS.Value - snap.EPSPrev.Value) / Math.Abs(snap.EPSPrev.Value)) * 100.0;
            }
            else
            {
                snap.EPSChangePct = null;
            }
        }
        else
        {
            snap.EPSPrev = null;
            snap.EPSChangePct = null;
        }

        // EarningsStable: last 4 consecutive periods positive (as returned, already in order)
        if (rows.Count >= 4)
        {
            snap.EarningsStable = rows.Take(4).All(x => (x.Eps) > 0);
        }
        else
        {
            snap.EarningsStable = null; // or false, depending on how you treat insufficient data
        }
    }


    private static int PrevQuarterKey(int key)
    {
        int year = key / 10;
        int q = key % 10;

        if (q >= 2 && q <= 4) return year * 10 + (q - 1);
        return (year - 1) * 10 + 4; // Q1 -> prev year Q4
    }

    private static List<EpsRow> ParseEpsRows(JArray epsData)
    {
        var list = new List<EpsRow>();

        foreach (var token in epsData)
        {
            if (token is not JObject o) continue;

            var termRaw = ((string?)o["term"])?.Trim();
            var yearRaw = ((string?)o["year"])?.Trim();
            var epsRaw = ((string?)o["eps"])?.Trim();

            if (!int.TryParse(yearRaw, out var year)) continue;
            var eps = ParseDouble(epsRaw);
            if (!eps.HasValue) continue;

            var term = NormalizeEpsTerm(termRaw);
            if (term == null) continue;

            list.Add(new EpsRow(year, term, eps.Value));
        }

        return list;
    }

    private static string? NormalizeEpsTerm(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var t = raw.Trim().ToLowerInvariant().Replace(" ", "");

        if (t == "yr" || t.Contains("year"))
            return "YR";

        if (t == "3m") return "3M";
        if (t == "6m") return "6M";
        if (t == "9m") return "9M";

        return null;
    }

    private static List<PeriodPoint> BuildQuarterSeries(List<EpsRow> rows)
    {
        var byYear = rows
            .GroupBy(r => r.Year)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => x.Term).ToDictionary(gg => gg.Key, gg => gg.First().Eps)
            );

        var points = new List<PeriodPoint>();

        foreach (var (year, terms) in byYear)
        {
            if (terms.TryGetValue("3M", out var m3))
                points.Add(new PeriodPoint(year * 10 + 1, m3));

            if (terms.TryGetValue("6M", out var m6) && terms.TryGetValue("3M", out m3))
                points.Add(new PeriodPoint(year * 10 + 2, m6 - m3));

            if (terms.TryGetValue("9M", out var m9) && terms.TryGetValue("6M", out m6))
                points.Add(new PeriodPoint(year * 10 + 3, m9 - m6));

            if (terms.TryGetValue("YR", out var yr) && terms.TryGetValue("9M", out m9))
                points.Add(new PeriodPoint(year * 10 + 4, yr - m9));
        }

        return points
            .GroupBy(p => p.Key)
            .Select(g => g.First())
            .ToList();
    }

    // =====================================================================
    // Utilities
    // =====================================================================

    private static double? GetAny(JObject? data, int index, params string[] keys)
    {
        if (data == null) return null;

        foreach (var k in keys)
        {
            if (data.TryGetValue(k, StringComparison.OrdinalIgnoreCase, out var token))
            {
                if (token is JArray arr)
                {
                    if (index >= 0 && index < arr.Count)
                        return ParseDouble(arr[index]?.ToString());
                }
            }
        }

        return null;
    }

    private static double? SafeDivide(double? numerator, double? denominator)
    {
        if (!numerator.HasValue || !denominator.HasValue) return null;
        if (Math.Abs(denominator.Value) < 1e-9) return null;
        return numerator.Value / denominator.Value;
    }

    private static double? ParseDouble(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().Replace(",", "");
        if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v))
            return v;
        return null;
    }

    private static DateTime? ParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var dt))
            return dt;
        return null;
    }

    private static string Grade(FundamentalSnapshot s)
    {
        // lightweight (real decision comes from FundamentalScorer)
        int pts = 0;

        if (s.OperatingCashFlowPositive == true) pts += 2;
        if (s.DebtToEquity.HasValue && s.DebtToEquity.Value < 1.2) pts += 2;
        if (s.CurrentRatio.HasValue && s.CurrentRatio.Value >= 1.2) pts += 1;
        if (s.ROE.HasValue && s.ROE.Value >= 12) pts += 2;
        if (s.EPSChangePct.HasValue && s.EPSChangePct.Value >= 5) pts += 1;
        if (s.EarningsStable == true) pts += 1;

        return pts switch
        {
            >= 8 => "A",
            >= 6 => "B",
            >= 4 => "C",
            _ => "D"
        };
    }
}
