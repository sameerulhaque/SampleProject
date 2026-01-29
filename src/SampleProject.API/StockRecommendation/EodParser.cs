using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class EodParser
    {
        // row format: [epochSeconds, close, volume, low]
        public static List<EodPoint> Parse(IReadOnlyList<IReadOnlyList<double>> rows)
        {
            var list = new List<EodPoint>(rows.Count);

            foreach (var r in rows)
            {
                if (r.Count < 4) continue;

                var epoch = (long)r[0];
                var close = r[1];
                var volume = r[2];
                var low = r[3];

                var dt = DateTimeOffset.FromUnixTimeSeconds(epoch);
                list.Add(new EodPoint(dt, close, low, volume));
            }

            return list.OrderBy(x => x.Date).ToList();
        }
    }
}
