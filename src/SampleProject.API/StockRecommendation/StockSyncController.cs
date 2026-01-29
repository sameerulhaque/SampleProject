
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SampleProject.API.StockRecommendation.Api;
using SampleProject.API.StockRecommendation.Scoring;
using SampleProject.API.StockRecommendation.Sync;
using SampleProject.Infrastructure.Dapper;
using System;
using System.Collections.Generic;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace SampleProject.API.StockRecommendation;

[ApiController]
[Route("api/[controller]")]
public sealed class StockSyncController : ControllerBase
{
    private readonly IDapperDbConnectionFactory _dbConnectionFactory;
    private readonly HttpClient _httpClient;

    public StockSyncController(IDapperDbConnectionFactory dbConnectionFactory, IHttpClientFactory httpClientFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
        _httpClient = httpClientFactory.CreateClient();
    }

    // -------------------------------------------
    // 1) EOD SYNC (calls EOD + sector/market + fundamentals)
    //    Saves everything required for intraday-only sync later.
    // -------------------------------------------
    [HttpGet("sync-prices")]
    public async Task<IActionResult> SyncStockPrices()
    {
        try
        {
            using var repo = _dbConnectionFactory.GetInstance();
            var stocks = (await repo.QueryAsync<dynamic>("SELECT * FROM NextTrade_Signals")).ToList();

            var dps = new PsxDpsClient(_httpClient);
            var khi = new KhistocksClient(_httpClient);
            var sar = new SarmaayaClient(_httpClient);

            var cfg = ScoringConfig.Default;

            var updated = new List<dynamic>();

            foreach (var stock in stocks)
            {
                try
                {
                    var row = await StockSyncOrchestrator.BuildEodComputedRowAsync(stock, dps, khi, sar, cfg);
                    if (row != null) updated.Add(row);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"EOD sync error {stock.Symbol}: {ex.Message}");
                }
            }

            updated = updated.OrderByDescending(x => (int)x.Confidence).ToList();

            // Replace table (your existing behavior)
            await repo.ExecuteAsync("DELETE FROM NextTrade_Signals");

            const string insertSql = @"
INSERT INTO NextTrade_Signals
(CreatedAt, CreatedBy, UpdatedBy, Symbol, UserId, Type, StopLoss, BuyRangeMin, BuyRangeMax, Status, IsPrivate,
 Description, Targets, Supports, Resistances, Reasoning, Timeframe, RiskLevel, Confidence, ScoreNotes,
 LikesCount, ViewsCount, ExpiresAt, CompletedAt, ActualExitPrice, ProfitLoss, Trend, Sector, ClosingPrice,
 WasProfit, ClosingNotes, ClosedAt, IsAdminLiked, Likes, ImageURL, Price, ChangePercentage)
VALUES
(@CreatedAt, @CreatedBy, @UpdatedBy, @Symbol, @UserId, @Type, @StopLoss, @BuyRangeMin, @BuyRangeMax, @Status, @IsPrivate,
 @Description, @Targets, @Supports, @Resistances, @Reasoning, @Timeframe, @RiskLevel, @Confidence, @ScoreNotes,
 @LikesCount, @ViewsCount, @ExpiresAt, @CompletedAt, @ActualExitPrice, @ProfitLoss, @Trend, @Sector, @ClosingPrice,
 @WasProfit, @ClosingNotes, @ClosedAt, @IsAdminLiked, @Likes, @ImageURL, @Price, @ChangePercentage)
";

            await repo.ExecuteAsync(insertSql, updated);

            return Ok(new { ok = true, count = updated.Count });
        }
        catch
        {
            return BadRequest(new { ok = false });
        }
    }

    // -------------------------------------------
    // 2) INTRADAY-ONLY SYNC (NO EOD calls)
    //    Uses stored buy range, stoploss, targets, resistances.
    // -------------------------------------------
    [HttpGet("sync-intraday")]
    public async Task<IActionResult> SyncIntraday()
    {
        try
        {
            using var repo = _dbConnectionFactory.GetInstance();
            var stocks = (await repo.QueryAsync<dynamic>("SELECT * FROM NextTrade_Signals")).ToList();

            var dps = new PsxDpsClient(_httpClient);

            foreach (var stock in stocks)
            {
                try
                {
                    var upd = await StockSyncOrchestrator.BuildIntradayUpdateAsync(stock, dps);
                    if (upd == null) continue;

                    // Merge intraday into ScoreNotes JSON (keeps EOD meta)
                    string? oldNotes = stock.ScoreNotes as string;
                    string mergedNotes = MergeJson(oldNotes, JObject.FromObject(upd));

                    const string updateSql = @"
UPDATE NextTrade_Signals
SET Price = @Price,
    ClosingPrice = @ClosingPrice,
    StopLoss = @StopLoss,
    ScoreNotes = @ScoreNotes,
    ClosingNotes = @ClosingNotes,
    UpdatedBy = @UpdatedBy
WHERE Symbol = @Symbol
";

                    var closingNotes = $"Intra: {upd.IntradayDecision} | Sell: {upd.IntradaySellAction} @{(upd.IntradaySellPrice ?? 0):0.##} | dist={upd.IntradayDistribution} abs={upd.IntradayAbsorption}";

                    await repo.ExecuteAsync(updateSql, new
                    {
                        Symbol = upd.Symbol,
                        Price = upd.Price,
                        ClosingPrice = upd.ClosingPrice,
                        StopLoss = upd.StopLoss,
                        ScoreNotes = mergedNotes,
                        ClosingNotes = closingNotes,
                        UpdatedBy = stock.UpdatedBy
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Intraday sync error {stock.Symbol}: {ex.Message}");
                }
            }

            return Ok(new { ok = true });
        }
        catch
        {
            return BadRequest(new { ok = false });
        }
    }

    private static string MergeJson(string? oldJson, JObject newObj)
    {
        try
        {
            var root = string.IsNullOrWhiteSpace(oldJson) ? new JObject() : JObject.Parse(oldJson);
            root["intraday"] = newObj;
            return root.ToString(Formatting.None);
        }
        catch
        {
            return JObject.FromObject(new { intraday = newObj }).ToString(Formatting.None);
        }
    }
}
