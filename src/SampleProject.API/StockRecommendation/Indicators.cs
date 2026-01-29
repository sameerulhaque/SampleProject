using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class Indicators
    {
        public static double[] Sma(IReadOnlyList<double> values, int period)
        {
            int n = values.Count;
            var sma = new double[n];
            double sum = 0;
            var q = new Queue<double>();

            for (int i = 0; i < n; i++)
            {
                sum += values[i];
                q.Enqueue(values[i]);

                if (q.Count > period) sum -= q.Dequeue();

                sma[i] = q.Count < period ? double.NaN : (sum / period);
            }

            return sma;
        }

        public static double[] Ema(IReadOnlyList<double> values, int period)
        {
            var n = values.Count;
            var ema = new double[n];
            if (n == 0) return ema;

            double k = 2.0 / (period + 1.0);

            int seedCount = Math.Min(period, n);
            double seed = values.Take(seedCount).Average();
            ema[seedCount - 1] = seed;

            for (int i = 0; i < seedCount - 1; i++) ema[i] = double.NaN;

            for (int i = seedCount; i < n; i++)
                ema[i] = (values[i] - ema[i - 1]) * k + ema[i - 1];

            if (n < period)
            {
                for (int i = 0; i < n - 1; i++) ema[i] = double.NaN;
                ema[n - 1] = values.Average();
            }

            return ema;
        }

        public static double[] Roc(IReadOnlyList<double> close, int period)
        {
            var n = close.Count;
            var roc = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (i < period || close[i - period] == 0) roc[i] = double.NaN;
                else roc[i] = ((close[i] - close[i - period]) / close[i - period]) * 100.0;
            }
            return roc;
        }

        // Wilder RSI
        public static double[] Rsi(IReadOnlyList<double> close, int period = 14)
        {
            var n = close.Count;
            var rsi = new double[n];
            for (int i = 0; i < n; i++) rsi[i] = double.NaN;
            if (n <= period) return rsi;

            double gain = 0, loss = 0;

            for (int i = 1; i <= period; i++)
            {
                var diff = close[i] - close[i - 1];
                if (diff >= 0) gain += diff;
                else loss -= diff;
            }

            gain /= period;
            loss /= period;

            double rs = loss == 0 ? double.PositiveInfinity : gain / loss;
            rsi[period] = 100.0 - (100.0 / (1.0 + rs));

            for (int i = period + 1; i < n; i++)
            {
                var diff = close[i] - close[i - 1];
                var g = diff > 0 ? diff : 0;
                var l = diff < 0 ? -diff : 0;

                gain = (gain * (period - 1) + g) / period;
                loss = (loss * (period - 1) + l) / period;

                rs = loss == 0 ? double.PositiveInfinity : gain / loss;
                rsi[i] = 100.0 - (100.0 / (1.0 + rs));
            }

            return rsi;
        }

        public static (double[] macd, double[] signal, double[] hist) Macd(IReadOnlyList<double> close, int fast = 12, int slow = 26, int signalPeriod = 9)
        {
            var emaFast = Ema(close, fast);
            var emaSlow = Ema(close, slow);

            int n = close.Count;
            var macd = new double[n];

            for (int i = 0; i < n; i++)
                macd[i] = (double.IsNaN(emaFast[i]) || double.IsNaN(emaSlow[i])) ? double.NaN : emaFast[i] - emaSlow[i];

            var macdClean = macd.Select(x => double.IsNaN(x) ? 0 : x).ToArray();
            var signal = Ema(macdClean, signalPeriod);

            var hist = new double[n];
            for (int i = 0; i < n; i++)
                hist[i] = (double.IsNaN(macd[i]) || double.IsNaN(signal[i])) ? double.NaN : macd[i] - signal[i];

            return (macd, signal, hist);
        }

        public static double[] Obv(IReadOnlyList<double> close, IReadOnlyList<double> volume)
        {
            int n = close.Count;
            var obv = new double[n];
            if (n == 0) return obv;

            obv[0] = 0;
            for (int i = 1; i < n; i++)
            {
                if (close[i] > close[i - 1]) obv[i] = obv[i - 1] + volume[i];
                else if (close[i] < close[i - 1]) obv[i] = obv[i - 1] - volume[i];
                else obv[i] = obv[i - 1];
            }
            return obv;
        }

        // Volume Price Trend (VPT)
        public static double[] Vpt(IReadOnlyList<double> close, IReadOnlyList<double> volume)
        {
            int n = close.Count;
            var vpt = new double[n];
            if (n == 0) return vpt;

            vpt[0] = 0;
            for (int i = 1; i < n; i++)
            {
                if (close[i - 1] == 0) { vpt[i] = vpt[i - 1]; continue; }
                var pct = (close[i] - close[i - 1]) / close[i - 1];
                vpt[i] = vpt[i - 1] + volume[i] * pct;
            }
            return vpt;
        }

        public static double LastValid(double[] arr)
        {
            for (int i = arr.Length - 1; i >= 0; i--)
                if (!double.IsNaN(arr[i]) && !double.IsInfinity(arr[i])) return arr[i];
            return double.NaN;
        }

        public static double SlopeLast(double[] series, int lookback)
        {
            int n = series.Length;
            if (n == 0) return 0;

            int end = n - 1;
            double last = FindNearestValid(series, end, -1);
            if (double.IsNaN(last)) return 0;

            int startIndex = Math.Max(0, end - lookback);
            double prev = FindNearestValid(series, startIndex, -1);
            if (double.IsNaN(prev)) prev = FindNearestValid(series, startIndex, +1);
            if (double.IsNaN(prev)) return 0;

            return last - prev;
        }

        public static List<int> PivotHighs(IReadOnlyList<double> series, int leftRight = 3)
        {
            var pivots = new List<int>();
            for (int i = leftRight; i < series.Count - leftRight; i++)
            {
                var v = series[i];
                bool isHigh = true;
                for (int k = 1; k <= leftRight; k++)
                {
                    if (series[i - k] >= v) { isHigh = false; break; }
                    if (series[i + k] >= v) { isHigh = false; break; }
                }
                if (isHigh) pivots.Add(i);
            }
            return pivots;
        }

        public static List<int> PivotLows(IReadOnlyList<double> series, int leftRight = 3)
        {
            var pivots = new List<int>();
            for (int i = leftRight; i < series.Count - leftRight; i++)
            {
                var v = series[i];
                bool isLow = true;
                for (int k = 1; k <= leftRight; k++)
                {
                    if (series[i - k] <= v) { isLow = false; break; }
                    if (series[i + k] <= v) { isLow = false; break; }
                }
                if (isLow) pivots.Add(i);
            }
            return pivots;
        }

        private static double FindNearestValid(double[] series, int start, int dir)
        {
            if (dir == 0) dir = -1;
            int i = start;
            while (i >= 0 && i < series.Length)
            {
                var v = series[i];
                if (!double.IsNaN(v) && !double.IsInfinity(v)) return v;
                i += dir;
            }
            return double.NaN;
        }
    }
}
