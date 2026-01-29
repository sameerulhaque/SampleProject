using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class VolumeSignals
    {
        public static double RelativeVolume(double todayVolume, double avgVolume)
        {
            if (avgVolume <= 0) return 1.0;
            return todayVolume / avgVolume;
        }

        public static double VolumeExpansionRatio(IReadOnlyList<double> volume, int n = 10)
        {
            if (volume.Count < n * 2) return double.NaN;

            var last = volume.Skip(volume.Count - n).Average();
            var prev = volume.Skip(volume.Count - n * 2).Take(n).Average();

            if (prev <= 0) return double.NaN;
            return last / prev;
        }

        public static double UpDownVolumeBalance(IReadOnlyList<double> close, IReadOnlyList<double> volume, int n = 20)
        {
            if (close.Count < n + 1) return double.NaN;

            double up = 0, down = 0;
            for (int i = close.Count - n; i < close.Count; i++)
            {
                if (i == 0) continue;
                if (close[i] > close[i - 1]) up += volume[i];
                else if (close[i] < close[i - 1]) down += volume[i];
            }

            var total = up + down;
            if (total <= 0) return 0;

            return (up - down) / total; // [-1..+1]
        }

        public static bool BreakoutWithVolume(IReadOnlyList<double> close, IReadOnlyList<double> volume, IReadOnlyList<double> volSma, int lookback = 20, double minRelVol = 1.35)
        {
            if (close.Count < lookback + 1) return false;

            var lastClose = close[^1];
            var prevHigh = close.Skip(close.Count - lookback - 1).Take(lookback).Max();

            var avgVol = volSma.Count > 0 ? volSma[^1] : double.NaN;
            if (double.IsNaN(avgVol) || avgVol <= 0) return false;

            var relVol = volume[^1] / avgVol;
            return lastClose > prevHigh && relVol >= minRelVol;
        }
    }
}
