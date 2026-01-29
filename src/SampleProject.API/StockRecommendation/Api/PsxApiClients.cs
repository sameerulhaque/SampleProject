
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SampleProject.API.StockRecommendation;
using System.Net.Http;
using System.Text;

namespace SampleProject.API.StockRecommendation.Api;

public sealed class PsxDpsClient
{
    private readonly HttpClient _http;
    public PsxDpsClient(HttpClient http) => _http = http;

    public async Task<JObject?> GetEodRaw(string symbol)
    {
        var resp = await _http.GetAsync($"https://dps.psx.com.pk/timeseries/eod/{symbol}");
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync();
        return JsonConvert.DeserializeObject<JObject>(json);
    }

    public async Task<IReadOnlyList<EodPoint>> GetEod(string symbol)
    {
        var obj = await GetEodRaw(symbol);
        if (obj == null) return Array.Empty<EodPoint>();
        if ((int?)obj["status"] != 1) return Array.Empty<EodPoint>();
        var data = obj["data"]?.ToObject<List<List<double>>>();
        if (data == null || data.Count == 0) return Array.Empty<EodPoint>();
        return EodParser.Parse(data);
    }

    public async Task<JObject?> GetIntradayRaw(string symbol)
    {
        var resp = await _http.GetAsync($"https://dps.psx.com.pk/timeseries/int/{symbol}");
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync();
        return JsonConvert.DeserializeObject<JObject>(json);
    }

    public async Task<List<List<double>>?> GetIntradayData(string symbol)
    {
        var obj = await GetIntradayRaw(symbol);
        if (obj == null) return null;
        if ((int?)obj["status"] != 1) return null;
        var data = obj["data"]?.ToObject<List<List<double>>>();
        return data;
    }
}

public sealed class KhistocksClient
{
    private readonly HttpClient _http;
    public KhistocksClient(HttpClient http) => _http = http;

    public async Task<JObject?> GetFinancialDataBr(string symbol)
    {
        // https://www.khistocks.com/company/financial_data_br (POST) payload: iksecode=HUBC
        var content = new StringContent($"iksecode={symbol}", Encoding.UTF8, "application/x-www-form-urlencoded");
        var resp = await _http.PostAsync("https://www.khistocks.com/company/financial_data_br", content);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync();
        return JsonConvert.DeserializeObject<JObject>(json);
    }

    public async Task<JArray?> GetEps(string symbol)
    {
        var resp = await _http.GetAsync($"https://www.khistocks.com/company/getcompeps/{symbol}");
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync();
        return JsonConvert.DeserializeObject<JArray>(json);
    }
}

public sealed class SarmaayaClient
{
    private readonly HttpClient _http;
    public SarmaayaClient(HttpClient http) => _http = http;

    public async Task<JObject?> GetSectorDetails(string sectorId)
    {
        var resp = await _http.GetAsync($"https://beta-restapi.sarmaaya.pk/api/sectors/details/{sectorId}");
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync();
        return JsonConvert.DeserializeObject<JObject>(json);
    }

    public async Task<JObject?> GetSectorChart(string sectorId)
    {
        var resp = await _http.GetAsync($"https://beta-restapi.sarmaaya.pk/api/sectors/sector-chart/{sectorId}");
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync();
        return JsonConvert.DeserializeObject<JObject>(json);
    }

    public async Task<JObject?> GetKse100History(int days = 365)
    {
        var resp = await _http.GetAsync($"https://beta-restapi.sarmaaya.pk/api/indices/price-history/KSE100?days={days}");
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync();
        return JsonConvert.DeserializeObject<JObject>(json);
    }
}
