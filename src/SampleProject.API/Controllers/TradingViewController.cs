using Dapper;
using Microsoft.AspNetCore.Mvc;
using SampleProject.Infrastructure.Dapper;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YourApp.Api.Controllers;

[ApiController]
[Route("api/tradingview")]
public sealed class TradingViewController : ControllerBase
{
    private readonly IDapperDbConnectionFactory _dbConnectionFactory;
    private readonly HttpClient _httpClient;

    public TradingViewController(IDapperDbConnectionFactory dbConnectionFactory, HttpClient httpClient)
    {
        _dbConnectionFactory = dbConnectionFactory;
        _httpClient = httpClient;
    }


    [HttpPost("ideas/import-psx")]
    public async Task<IActionResult> ImportPsxIdeas(CancellationToken ct)
    {
        using var _repository = _dbConnectionFactory.GetInstance();


        using var http = new HttpClient
        {
            BaseAddress = new Uri("https://www.tradingview.com"),
            Timeout = TimeSpan.FromSeconds(60)
        };

        const int perPage = 100;
        int page = 1;

        var allIdeas = new List<TradingViewIdea>();

        // ---------- FETCH ALL PAGES ----------
        while (true)
        {
            var url =
                $"/api/v1/ideas/?page={page}&per_page={perPage}&by=THE-CHART-ALCHEMIST&locale=en&q=";

            var resp = await http.GetFromJsonAsync<TradingViewIdeasResponse>(url, ct);
            if (resp?.Results == null || resp.Results.Count == 0)
                break;

            allIdeas.AddRange(resp.Results);

            if (allIdeas.Count >= resp.Count)
                break;

            page++;
        }

        // ---------- MAP TO DB OBJECTS ----------
        var rows = new List<dynamic>();

        foreach (var idea in allIdeas)
        {
            if (idea.Symbol == null) continue;

            if (!string.Equals(idea.Symbol.Exchange, "PSX", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.Equals(idea.Symbol.Type, "stock", StringComparison.OrdinalIgnoreCase))
                continue;

            var desc = idea.Description ?? "";

            // BUY only & SELL not mentioned
         

            var symbol = idea.Symbol.Name?.Split(':').ElementAtOrDefault(1);
            if (string.IsNullOrWhiteSpace(symbol)) continue;

            var parsed = ParseLevels(desc);
            //if (parsed.Buys.Count == 0) continue;

            rows.Add(new
            {
                CreatedBy = 1,
                UpdatedBy = 1,
                CreatedAt = idea.CreatedAt,
                Symbol = symbol,
                UserId = 1,
                Type = "BUY",

                StopLoss = parsed.StopLoss,
                BuyRangeMin = parsed.BuyMin,
                BuyRangeMax = parsed.BuyMax,

                Status = "OPEN",
                IsPrivate = false,
                Reasoning = desc,

                Targets = parsed.Targets.Count > 0
                    ? string.Join(",", parsed.Targets)
                    : null,

                Supports = (string?)null,
                Resistances = (string?)null,
                Description = (string?)null,
                Timeframe = idea.Symbol.Interval,
                RiskLevel = InferRisk(desc, parsed),
                Confidence = parsed.RiskReward,

                ExpiresAt = (DateTime?)null,
                CompletedAt = (DateTime?)null,
                ActualExitPrice = (decimal?)null,
                ProfitLoss = (decimal?)null,

                Trend = "BULLISH",
                Sector = (string?)null,
                ClosingPrice = (decimal?)null,
                WasProfit = (bool?)null,
                ClosingNotes = (string?)null,
                ClosedAt = (DateTime?)null,

                IsAdminLiked = false,
                Likes = idea.LikesCount,

                ImageURL = idea.Image?.Middle,
                Price = parsed.BuyMax,
                ChangePercentage = (decimal?)null
            });
        }

        if (rows.Count == 0)
            return Ok("No eligible records found.");

        // ---------- SINGLE BATCH INSERT ----------
        const string sql = @"
INSERT INTO NextTrade_Signals
(
 CreatedAt, CreatedBy, UpdatedBy, Symbol, UserId, Type, StopLoss,
 BuyRangeMin, BuyRangeMax, Status, IsPrivate, Description,
 Targets, Supports, Resistances, Reasoning, Timeframe,
 RiskLevel, Confidence,
 ExpiresAt, CompletedAt, ActualExitPrice, ProfitLoss,
 Trend, Sector, ClosingPrice, WasProfit, ClosingNotes,
 ClosedAt, IsAdminLiked, Likes, ImageURL, Price, ChangePercentage
)
VALUES
(
 @CreatedAt, @CreatedBy, @UpdatedBy, @Symbol, @UserId, @Type, @StopLoss,
 @BuyRangeMin, @BuyRangeMax, @Status, @IsPrivate, @Description,
 @Targets, @Supports, @Resistances, @Reasoning, @Timeframe,
 @RiskLevel, @Confidence,
 @ExpiresAt, @CompletedAt, @ActualExitPrice, @ProfitLoss,
 @Trend, @Sector, @ClosingPrice, @WasProfit, @ClosingNotes,
 @ClosedAt, @IsAdminLiked, @Likes, @ImageURL, @Price, @ChangePercentage
)";

        rows = rows.GroupBy(x => x.Symbol).Select(x => x.OrderByDescending(x => x.CreatedAt).FirstOrDefault()).ToList();
        var updatedData = new List<dynamic>();
        foreach (var idea in rows)
        {
            var desc = idea.Description ?? "";
            if (Regex.IsMatch(desc, @"\bshort\b", RegexOptions.IgnoreCase)) continue;
            updatedData.Add(idea);
        }


        _repository.Execute(sql, updatedData);

        return Ok($"Inserted {rows.Count} signals in single batch.");
    }

    private static ParsedLevels ParseLevels(string desc)
    {
        decimal? Parse(string v)
            => decimal.TryParse(v.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;

        var buys = Regex.Matches(desc, @"Buy\s*\d+:\s*Rs\.?\s*([\d.,]+)", RegexOptions.IgnoreCase)
            .Select(m => Parse(m.Groups[1].Value))
            .Where(x => x != null)
            .Select(x => x!.Value)
            .OrderBy(x => x)
            .ToList();

        var targets = Regex.Matches(desc, @"TP\d+:\s*Rs\.?\s*([\d.,]+)", RegexOptions.IgnoreCase)
            .Select(m => Parse(m.Groups[1].Value))
            .Where(x => x != null)
            .Select(x => x!.Value)
            .ToList();

        decimal? sl = null;
        var slMatch = Regex.Match(desc, @"SL.*?Below\s*Rs\.?\s*([\d.,]+)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (slMatch.Success) sl = Parse(slMatch.Groups[1].Value);

        decimal? rr = null;
        var rrMatch = Regex.Match(desc, @"R:R:\s*\d+:(\d+(\.\d+)?)", RegexOptions.IgnoreCase);
        if (rrMatch.Success) rr = Parse(rrMatch.Groups[1].Value);

        return new ParsedLevels
        {
            Buys = buys,
            BuyMin = buys?.FirstOrDefault(),
            BuyMax = buys?.LastOrDefault(),
            Targets = targets,
            StopLoss = sl,
            RiskReward = rr
        };
    }
    // ----------------- Helpers (kept inside controller, no extra files) -----------------
    private static string InferRisk(string desc, ParsedLevels p)
    {
        if (desc.Contains("risk taker", StringComparison.OrdinalIgnoreCase))
            return "HIGH";

        if (p.RiskReward >= 6) return "LOW";
        if (p.RiskReward >= 3) return "MEDIUM";

        return "HIGH";
    }
    private static string ExtractSymbolCode(string? symbolName)
    {
        if (string.IsNullOrWhiteSpace(symbolName)) return "";
        var parts = symbolName.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 2 ? parts[1] : symbolName;
    }

    private static bool EqualsIgnoreCase(string? a, string b)
        => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    private static string SqlEscape(string? s)
        => (s ?? "").Replace("'", "''");

    private static string ToSqlNumber(decimal value)
        => value.ToString(CultureInfo.InvariantCulture);

    private static string InferRiskLevel(string desc, ParsedLevels p)
    {
        // Very simple heuristics (tune as you like):
        // - "risk takers" => HIGH
        // - R:R >= 6 => LOW, 3..6 => MEDIUM, <3 => HIGH (if we can parse)
        if (Regex.IsMatch(desc, @"risk\s*takers?", RegexOptions.IgnoreCase))
            return "HIGH";

        if (p.RiskReward is not null)
        {
            var rr = p.RiskReward.Value;
            if (rr >= 6m) return "LOW";
            if (rr >= 3m) return "MEDIUM";
            return "HIGH";
        }

        return "LOW";
    }

    private static ParsedLevels ParseTradeLevels(string desc)
    {
        // Buy: "Buy 1: Rs. 397" (works with bullets and optional spaces)
        var buyMatches = Regex.Matches(desc,
            @"Buy\s*\d+\s*:\s*(?:Rs\.?|PKR)?\s*([0-9]+(?:[,\s][0-9]{3})*(?:\.[0-9]+)?|[0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase);

        // Targets: "TP1: Rs. 429" etc.
        var tpMatches = Regex.Matches(desc,
            @"\bTP\s*\d+\s*:\s*(?:Rs\.?|PKR)?\s*([0-9]+(?:[,\s][0-9]{3})*(?:\.[0-9]+)?|[0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase);

        // SL: "SL (...): Below Rs. 362"
        var slMatch = Regex.Match(desc,
            @"\bSL\b.*?Below\s*(?:Rs\.?|PKR)?\s*([0-9]+(?:[,\s][0-9]{3})*(?:\.[0-9]+)?|[0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        // R:R: "R:R: 1:7.82" => take second number
        var rrMatch = Regex.Match(desc,
            @"R\s*:\s*R\s*:\s*\d+(?:\.\d+)?\s*:\s*([0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase);

        var buys = new List<decimal>();
        foreach (Match m in buyMatches)
        {
            var n = ParseDecimalLoose(m.Groups[1].Value);
            if (n is not null) buys.Add(n.Value);
        }

        var tps = new List<decimal>();
        foreach (Match m in tpMatches)
        {
            var n = ParseDecimalLoose(m.Groups[1].Value);
            if (n is not null) tps.Add(n.Value);
        }

        decimal? sl = null;
        if (slMatch.Success)
            sl = ParseDecimalLoose(slMatch.Groups[1].Value);

        decimal? rr = null;
        if (rrMatch.Success)
            rr = ParseDecimalLoose(rrMatch.Groups[1].Value);

        buys.Sort();

        return new ParsedLevels
        {
            Buys = buys,
            BuyMin = buys.Count > 0 ? buys[0] : 0m,
            BuyMax = buys.Count > 0 ? buys[^1] : 0m,
            Targets = tps,
            StopLoss = sl,
            RiskReward = rr
        };
    }

    private static decimal? ParseDecimalLoose(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // remove spaces, remove thousand separators (comma or space)
        var cleaned = raw.Trim()
            .Replace(" ", "")
            .Replace(",", "");

        if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            return d;

        return null;
    }

    private sealed class ParsedLevels
    {
        public List<decimal> Buys { get; set; } = new();
        public decimal? BuyMin { get; set; }
        public decimal? BuyMax { get; set; }
        public List<decimal> Targets { get; set; } = new();
        public decimal? StopLoss { get; set; }
        public decimal? RiskReward { get; set; }
    }
}

// ----------------- Minimal DTOs for this endpoint -----------------

public sealed class TradingViewIdeasResponse
{
    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("page_size")]
    public int PageSize { get; set; }

    [JsonPropertyName("page_count")]
    public int PageCount { get; set; }

    [JsonPropertyName("next")]
    public string? Next { get; set; }

    [JsonPropertyName("previous")]
    public string? Previous { get; set; }

    [JsonPropertyName("results")]
    public List<TradingViewIdea> Results { get; set; } = new();
}

public sealed class TradingViewIdea
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [JsonPropertyName("symbol")]
    public TradingViewSymbol? Symbol { get; set; }

    [JsonPropertyName("user")]
    public TradingViewUser? User { get; set; }

    [JsonPropertyName("image")]
    public TradingViewImage? Image { get; set; }
    [JsonPropertyName("likes_count")]
    public int LikesCount { get; set; }
}

public sealed class TradingViewSymbol
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("exchange")]
    public string? Exchange { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }
    [JsonPropertyName("interval")]
    public string Interval { get; set; }
}

public sealed class TradingViewUser
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
}

public sealed class TradingViewImage
{
    [JsonPropertyName("middle")]
    public string? Middle { get; set; }
}
