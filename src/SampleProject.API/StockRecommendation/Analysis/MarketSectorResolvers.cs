
using Newtonsoft.Json.Linq;
using SampleProject.API.StockRecommendation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SampleProject.API.StockRecommendation.Analysis;

public static class MarketRegimeResolver
{
    public static MarketRegime FromKse100History(JObject? kse100History)
    {
        try
        {
            var arr = kse100History?["response"] as JArray;
            if (arr == null || arr.Count < 60) return MarketRegime.Unknown;

            var closes = arr
                .Select(x => new { price = (double?)x["price"] ?? 0, date = (DateTime?)x["date"] })
                .Where(x => x.price > 0)
                .OrderBy(x => x.date)
                .Select(x => x.price)
                .ToList();

            if (closes.Count < 60) return MarketRegime.Unknown;

            double ema20 = Ema(closes, 20).Last();
            double ema50 = Ema(closes, 50).Last();
            double last = closes.Last();


            var emaSeries20 = Ema(closes, 20);
            double slope20 = emaSeries20.Last() - emaSeries20.TakeLast(5).First();


            if (last > ema20 && ema20 > ema50 && slope20 > 0) return MarketRegime.RiskOn;
            if (last < ema20 && ema20 < ema50) return MarketRegime.RiskOff;
            return MarketRegime.Neutral;
        }
        catch { return MarketRegime.Unknown; }
    }

    private static List<double> Ema(List<double> values, int period)
    {
        var ema = new List<double>();
        double k = 2.0 / (period + 1);
        double prev = values[0];
        ema.Add(prev);
        for (int i = 1; i < values.Count; i++)
        {
            prev = values[i] * k + prev * (1 - k);
            ema.Add(prev);
        }
        return ema;
    }
}

public static class SectorHealthResolver
{
    public static SectorHealth FromSectorChart(JObject? sectorChart)
    {
        try
        {
            var arr = sectorChart?["response"] as JArray;
            if (arr == null || arr.Count < 30) return SectorHealth.Unknown;

            var vals = arr
               .Select(x => new { price = (double?)x["value"] ?? 0, date = (DateTime?)x["date"] })
               .Where(x => x.price > 0)
               .OrderBy(x => x.date)
               .Select(x => x.price)
               .ToList();

            if (vals.Count < 30) return SectorHealth.Unknown;

            // Simple: 20 EMA slope
            var ema20 = Ema(vals, 20);
            double slope = ema20.Last() - ema20.TakeLast(10).First();

            if (slope > 0) return SectorHealth.Leading;
            if (slope < 0) return SectorHealth.Lagging;
            return SectorHealth.Neutral;
        }
        catch { return SectorHealth.Unknown; }
    }

    private static List<double> Ema(List<double> values, int period)
    {
        var ema = new List<double>();
        double k = 2.0 / (period + 1);
        double prev = values[0];
        ema.Add(prev);
        for (int i = 1; i < values.Count; i++)
        {
            prev = values[i] * k + prev * (1 - k);
            ema.Add(prev);
        }
        return ema;
    }
}
