using Newtonsoft.Json.Linq;

namespace SampleProject.API.StockRecommendation
{
    public static class SectorJson
    {
        public static string? GetName(string? sectorJson)
        {
            if (string.IsNullOrWhiteSpace(sectorJson)) return null;
            var j = JObject.Parse(sectorJson);

            // Try common keys (adjust based on your API response)
            return (string?)j.SelectToken("$.name")
                ?? (string?)j.SelectToken("$.sectorName")
                ?? (string?)j.SelectToken("$.data.name")
                ?? (string?)j.SelectToken("$.data.sectorName");
        }

        public static string? GetId(string? sectorJson)
        {
            if (string.IsNullOrWhiteSpace(sectorJson)) return null;
            var j = JObject.Parse(sectorJson);

            return (string?)j.SelectToken("$.id")
                ?? (string?)j.SelectToken("$.sectorId")
                ?? (string?)j.SelectToken("$.data.id")
                ?? (string?)j.SelectToken("$.data.sectorId");
        }
    }

}
