using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class Patterns
    {
        public static (bool found, double neckline) TryDoubleBottom(IReadOnlyList<double> low, IReadOnlyList<double> close)
        {
            for (int i = 20; i < low.Count - 10; i++)
            {
                for (int j = i + 10; j < Math.Min(i + 120, low.Count); j++)
                {
                    var diff = Math.Abs(low[i] - low[j]) / low[i] * 100.0;
                    if (diff <= 2.5)
                    {
                        var neckline = close.Skip(i).Take(j - i + 1).Max();
                        if (close[^1] > neckline * 1.005)
                            return (true, neckline);
                    }
                }
            }
            return (false, 0);
        }
    }
}
