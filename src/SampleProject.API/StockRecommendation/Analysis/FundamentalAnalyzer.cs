
using Newtonsoft.Json.Linq;
using SampleProject.API.StockRecommendation;
using System;
using System.Globalization;
using System.Linq;

namespace SampleProject.API.StockRecommendation.Analysis;

public static class FundamentalAnalyzer
{
    public static FundamentalSnapshot Build(JObject? financialDataBr, JArray? epsData)
    {
        var snap = new FundamentalSnapshot();

        if (financialDataBr == null && epsData == null)
            return snap;

        snap.HasData = true;

        try
        {
            // balance_sheet: try to compute debt-to-equity and current ratio from latest year if columns exist
            var bs = financialDataBr?["balance_sheet"]?["data"] as JObject;
            if (bs != null)
            {
                // years aligned across columns
                var years = bs["Year"]?.ToObject<string[]>() ?? Array.Empty<string>();
                int idx0 = 0;

                double totalLiab = Get(bs, "Total Liabilities", idx0) ?? Get(bs, "Total Liability", idx0) ?? 0;
                double equity = Get(bs, "Shareholders Equity", idx0) ?? Get(bs, "Total Equity", idx0) ?? 0;

                double? de = (equity > 0 && totalLiab > 0) ? totalLiab / equity : null;
                snap.DebtToEquity = de;

                double totalLiabPrev = Get(bs, "Total Liabilities", idx0 + 1) ?? 0;
                double equityPrev = Get(bs, "Shareholders Equity", idx0 + 1) ?? 0;
                snap.DebtToEquityPrev = (equityPrev > 0 && totalLiabPrev > 0) ? totalLiabPrev / equityPrev : null;

                double ca = Get(bs, "Current Assets", idx0) ?? 0;
                double cl = Get(bs, "Current Liabilities", idx0) ?? 0;
                snap.CurrentRatio = (cl > 0 && ca > 0) ? ca / cl : null;
            }

            // income statement for ROE and net margin
            var isd = financialDataBr?["income_statement"]?["data"] as JObject;
            if (isd != null)
            {
                double netProfit = Get(isd, "Net Profit", 0) ?? Get(isd, "Profit After Tax", 0) ?? 0;
                double revenue = Get(isd, "Sales", 0) ?? Get(isd, "Revenue", 0) ?? 0;
                snap.NetMargin = (revenue > 0 && netProfit != 0) ? (netProfit / revenue) * 100.0 : null;
            }

            // cash flow
            var cf = financialDataBr?["cash_flow"]?["data"] as JObject;
            if (cf != null)
            {
                double ocf = Get(cf, "Net Cash From Operating Activities", 0)
                             ?? Get(cf, "Net Cash Flow From Operating Activities", 0)
                             ?? Get(cf, "Cash Generated From Operations", 0)
                             ?? 0;

                snap.OperatingCashFlowPositive = ocf > 0 ? true : (bool?)false;
            }

            // EPS YoY from eps list, using Yr term
            if (epsData != null && epsData.Count > 1)
            {
                var yr = epsData
                    .Select(x => new {
                        term = (string?)x["term"],
                        year = ParseInt((string?)x["year"]),
                        eps = ParseDouble((string?)x["eps"])
                    })
                    .Where(x => x.term != null && x.term.Equals("Yr", StringComparison.OrdinalIgnoreCase) && x.year.HasValue && x.eps.HasValue)
                    .OrderByDescending(x => x.year!.Value)
                    .ToList();

                if (yr.Count >= 2)
                {
                    double eps0 = yr[0].eps!.Value;
                    double eps1 = yr[1].eps!.Value;
                    if (Math.Abs(eps1) > 1e-9)
                        snap.EPSYoY = ((eps0 - eps1) / Math.Abs(eps1)) * 100.0;
                    snap.EarningsStable = yr.Take(4).All(x => x.eps!.Value > 0);
                }
            }

            // ROE approx: Net profit / Equity * 100 if both exist
            if (financialDataBr?["balance_sheet"]?["data"] is JObject bs2 && financialDataBr?["income_statement"]?["data"] is JObject is2)
            {
                double equity = Get(bs2, "Shareholders Equity", 0) ?? Get(bs2, "Total Equity", 0) ?? 0;
                double netProfit = Get(is2, "Net Profit", 0) ?? Get(is2, "Profit After Tax", 0) ?? 0;
                snap.ROE = (equity > 0 && netProfit != 0) ? (netProfit / equity) * 100.0 : null;
            }

            snap.Grade = Grade(snap);
        }
        catch
        {
            snap.HasData = true;
        }

        return snap;
    }

    private static string Grade(FundamentalSnapshot s)
    {
        int pts = 0;
        if (s.DebtToEquity.HasValue && s.DebtToEquity.Value < 1.2) pts += 2;
        if (s.CurrentRatio.HasValue && s.CurrentRatio.Value >= 1.2) pts += 1;
        if (s.ROE.HasValue && s.ROE.Value >= 12) pts += 2;
        if (s.EPSYoY.HasValue && s.EPSYoY.Value >= 10) pts += 2;
        if (s.OperatingCashFlowPositive == true) pts += 1;
        if (s.EarningsStable == true) pts += 1;

        return pts switch
        {
            >= 8 => "A",
            >= 6 => "B",
            >= 4 => "C",
            _ => "D"
        };
    }

    private static double? Get(JObject table, string key, int index)
    {
        if (!table.TryGetValue(key, StringComparison.OrdinalIgnoreCase, out var tok)) return null;
        var arr = tok as JArray;
        if (arr == null) return null;
        if (index < 0 || index >= arr.Count) return null;
        return ParseDouble(arr[index]?.ToString());
    }

    private static double? ParseDouble(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) return d;
        if (double.TryParse(s, NumberStyles.Any, CultureInfo.GetCultureInfo("en-US"), out d)) return d;
        return null;
    }

    private static int? ParseInt(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (int.TryParse(s, out var i)) return i;
        return null;
    }
}
