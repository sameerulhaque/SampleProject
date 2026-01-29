using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation.Analysis;

public static class IntradayEntrySignals
{
    // distribution: frequent down-ticks with above-average volume
    public static bool IsDistribution(IReadOnlyList<MinutePoint> mins, int lookback = 5)
    {
        if (mins == null || mins.Count < lookback + 1) return false;

        double avgVol = mins.Average(x => x.Volume);
        int distBars = 0;
        for (int i = mins.Count - lookback; i < mins.Count; i++)
        {
            if (i <= 0) continue;
            bool priceDown = mins[i].Price < mins[i - 1].Price;
            bool highVol = mins[i].Volume > avgVol * 1.1;
            if (priceDown && highVol) distBars++;
        }
        return distBars >= (int)(lookback * 0.6);
    }

    // absorption: price holds/edges up while volume elevated
    public static bool IsAbsorption(IReadOnlyList<MinutePoint> mins, int lookback = 5)
    {
        if (mins == null || mins.Count < lookback + 1) return false;

        double avgVol = mins.Average(x => x.Volume);
        int absBars = 0;
        for (int i = mins.Count - lookback; i < mins.Count; i++)
        {
            if (i <= 0) continue;
            bool priceNotDown = mins[i].Price >= mins[i - 1].Price;
            bool highVol = mins[i].Volume > avgVol * 1.1;
            if (priceNotDown && highVol) absBars++;
        }
        return absBars >= (int)(lookback * 0.6);
    }
}
