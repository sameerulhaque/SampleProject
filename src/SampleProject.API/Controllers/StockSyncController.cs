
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
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace StockRecommendationApi.Controllers;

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
            var stocks = (await repo.QueryAsync<dynamic>("SELECT * FROM NextTrade_Signals where IsShariah = 1")).ToList();

            var dps = new PsxDpsClient(_httpClient);
            var khi = new KhistocksClient(_httpClient);
            var sar = new SarmaayaClient(_httpClient);

            var cfg = ScoringConfig.Default;

            var updated = new List<dynamic>();

            foreach (var stock in stocks)
            {
                string sectorJsonOld = stock.Sector;
                if (string.IsNullOrEmpty(stock.Sector))
                {
                    try
                    {
                        stock.Sector = await sar.GetSectorDetailsRawAsync(stock.Symbol);
                    } catch { }
                }

                try
                {
                    var row = await StockSyncOrchestrator.BuildEodComputedRowAsync(stock, dps, khi, sar, cfg, sectorJsonOld);
                    if (row != null) updated.Add(row);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"EOD sync error {stock.Symbol}: {ex.Message}");
                }
            }

            //updated = updated.OrderByDescending(x => (int)x.Confidence).ToList();

            const string updateSql = @"
            UPDATE NextTrade_Signals
            SET
                UpdatedBy        = @UpdatedBy,
                Type             = @Type,
                StopLoss         = @StopLoss,
                BuyRangeMin      = @BuyRangeMin,
                BuyRangeMax      = @BuyRangeMax,
                Status           = @Status,
                Description      = @Description,
                Targets          = @Targets,
                Supports         = @Supports,
                Resistances      = @Resistances,
                Reasoning        = @Reasoning,
                Timeframe        = @Timeframe,
                RiskLevel        = @RiskLevel,
                Confidence       = @Confidence,
                ScoreNotes       = @ScoreNotes,
                ExpiresAt        = @ExpiresAt,
                CompletedAt      = @CompletedAt,
                ActualExitPrice  = @ActualExitPrice,
                ProfitLoss       = @ProfitLoss,
                Trend            = @Trend,
                Sector           = @Sector,
                ClosingPrice     = @ClosingPrice,
                WasProfit        = @WasProfit,
                ClosingNotes     = @ClosingNotes,
                ClosedAt         = @ClosedAt,
                ImageURL         = @ImageURL,
                Price            = @Price,
                PriceJSON        = @PriceJSON
            WHERE Symbol = @Symbol;";


            int affected = await repo.ExecuteAsync(updateSql, updated);

            return Ok(new { ok = true, count = updated.Count });
        }
        catch
        {
            return BadRequest(new { ok = false });
        }
    }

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
                    var upd = await IntradayFundamentalOverlay.BuildIntradayUpdateAsync(stock, dps);
                    if (upd == null) continue;

                    // Merge intraday into ScoreNotes JSON (keeps EOD meta)
                    string? oldNotes = stock.ScoreNotes as string;
                    //string mergedNotes = MergeJson(oldNotes, );

                    const string updateSql = @"
                    UPDATE NextTrade_Signals
                    SET Price = @Price,
                    ClosingPrice = @ClosingPrice,
                    StopLoss = @StopLoss,
                    IntraDay = @IntraDay,
                    ClosingNotes = @ClosingNotes,
                    UpdatedBy = @UpdatedBy
                    WHERE Symbol = @Symbol
                    ";

                    var closingNotes = $"Intra: {upd.IntradayDecision} | Sell: {upd.IntradaySellAction} @{(upd.IntradaySellPrice ?? 0):0.##} | dist={upd.IntradayDistribution} abs={upd.IntradayAbsorption}";
                    var sadads = JsonConvert.SerializeObject(upd);


                    await repo.ExecuteAsync(updateSql, new
                    {
                        Symbol = upd.Symbol,
                        Price = upd.Price,
                        ClosingPrice = upd.ClosingPrice,
                        StopLoss = upd.StopLoss,
                        IntraDay = sadads,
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

    [HttpGet("init-metadata")]
    public async Task<IActionResult> InitStockMetadata()
    {
        using var repo = _dbConnectionFactory.GetInstance();

        var dps = new PsxDpsClient(_httpClient);
        var khi = new KhistocksClient(_httpClient);
        var sar = new SarmaayaClient(_httpClient);

        var stocks = await repo.QueryAsync<dynamic>("SELECT Id, Symbol FROM NextTrade_Signals");

        var updated = new List<dynamic>();

        foreach (var stock in stocks)
        {
            try
            {
                var stockRes = await sar.GetStockDetailsRawAsync(stock.Symbol);
                if (string.IsNullOrWhiteSpace(stockRes))
                    continue;

                var stockJson = JObject.Parse(stockRes);
                var s = stockJson["response"];

                if (s == null) continue;

                string? sectorId = (string?)s["sectorid"];
                string? sectorJson = null;
                if (!string.IsNullOrWhiteSpace(sectorId))
                {
                    try
                    {
                        sectorJson = await sar.GetSectorDetailsRawAsync(sectorId);
                    }
                    catch(Exception ex) {
                        Console.WriteLine($"Init failed for {stock.Symbol}: {ex.Message}");
                    }
                }

                updated.Add(new
                {
                    Id = stock.Id,
                    ISIN = (string?)s["isin"],
                    IsShariah = (bool?)s["isshariah"] ?? false,
                    Sector = sectorJson
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Init failed for {stock.Symbol}: {ex.Message}");
            }
        }

        const string sql = @"
        UPDATE NextTrade_Signals
        SET
            ISIN = @ISIN,
            IsShariah = @IsShariah,
            Sector = @Sector
        WHERE Id = @Id";

        await repo.ExecuteAsync(sql, updated);

        return Ok($"Initialized metadata for {updated.Count} stocks");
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
