namespace SampleProject.API.StockRecommendation.Scoring
{
    using Newtonsoft.Json.Linq;

    public static class SectorConfidence
    {
        public sealed record SectorSnapshot(string? SectorId, string? SectorName, double Volume, double MarketCap, double IndexValue);

        public sealed record SectorResult(double Multiplier, int Score, string Notes, SectorSnapshot Snapshot);

        public static SectorResult ComputeMultiplier(string? previousSectorJson, string? currentSectorJson)
        {
            var cur = Parse(currentSectorJson);
            var prev = Parse(previousSectorJson);

            // If missing data → neutral
            if (cur.Volume <= 0 || cur.MarketCap <= 0)
                return new SectorResult(1.00, 0, "Sector details unavailable → neutral", cur);

            // Activity proxy: turnover ratio (volume scaled by market cap)
            // NOTE: This is NOT perfect, but it gives consistent “activity vs size” signal.
            var curTurnover = cur.Volume / cur.MarketCap; // tiny number
            var prevTurnover = (prev.Volume > 0 && prev.MarketCap > 0) ? (prev.Volume / prev.MarketCap) : curTurnover;

            // Changes (we compare with previous saved JSON to avoid extra API calls)
            double volChangePct = (prev.Volume > 0) ? ((cur.Volume - prev.Volume) / prev.Volume) * 100.0 : 0;
            double idxChangePct = (prev.IndexValue > 0) ? ((cur.IndexValue - prev.IndexValue) / prev.IndexValue) * 100.0 : 0;

            // Score: -5 .. +5
            int score = 0;

            // Turnover band (activity vs size)
            // Tune these thresholds later after you observe real values
            if (curTurnover >= prevTurnover * 1.25) score += 2;        // activity increased materially
            else if (curTurnover <= prevTurnover * 0.85) score -= 2;   // activity dropped materially

            // Sector index direction (rotation)
            if (idxChangePct >= 0.6) score += 2;
            else if (idxChangePct <= -0.6) score -= 2;

            // Sector volume direction (participation)
            if (volChangePct >= 20) score += 1;
            else if (volChangePct <= -20) score -= 1;

            // Clamp score
            score = Math.Max(-5, Math.Min(5, score));

            // Convert score → multiplier (Step-6 range: 0.85 .. 1.05)
            double mult =
                score >= 3 ? 1.05 :
                score >= 1 ? 1.00 :
                score == 0 ? 0.95 :
                score >= -2 ? 0.90 :
                0.85;

            string notes =
                $"Sector={cur.SectorName ?? cur.SectorId ?? "N/A"} | " +
                $"Vol={cur.Volume:0} ({volChangePct:+0.0;-0.0;0.0}%) | " +
                $"Idx={cur.IndexValue:0.##} ({idxChangePct:+0.0;-0.0;0.0}%) | " +
                $"Score={score} → Mult={mult:0.00}";

            return new SectorResult(mult, score, notes, cur);
        }

        private static SectorSnapshot Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new SectorSnapshot(null, null, 0, 0, 0);

            try
            {
                var j = JObject.Parse(json);

                // sarmaaya response you shared:
                // { success, message, response: { sectorId, sector, volume, marketCap, indexValue } }
                var r = j.SelectToken("$.response") ?? j;

                return new SectorSnapshot(
                    (string?)r["sectorId"],
                    (string?)r["sector"],
                    (double?)r["volume"] ?? 0,
                    (double?)r["marketCap"] ?? 0,
                    (double?)r["indexValue"] ?? 0
                );
            }
            catch
            {
                return new SectorSnapshot(null, null, 0, 0, 0);
            }
        }
    }

}
