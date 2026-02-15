using System;
using System.Collections.Generic;

namespace SampleProject.API.StockRecommendation
{
    // Input row format: [epochSeconds, close, volume, low]
    public sealed record EodPoint(DateTimeOffset Date, double Close, double Low, double Volume);

    public sealed record LevelPoint(double Price, double Strength, int Touches, DateTimeOffset? FirstTouch = null, DateTimeOffset? LastTouch = null);
    public sealed class BuyLeg
    {
        public int Priority { get; set; }              // 1..n
        public double Price { get; set; }              // anchor
        public double Min { get; set; }                // range min
        public double Max { get; set; }                // range max
        public int SizePct { get; set; }               // 0..100
        public string Reason { get; set; } = "";       // "ema20", "support1", etc.
    }

    public sealed class TradePlan
    {
        public double SuggestedBuyPrice { get; set; }      // entry trigger/limit suggestion
        public double StopLoss { get; set; }              // hard stop
        public double? TakeProfit1 { get; set; }          // optional partial
        public double? TakeProfit2 { get; set; }          // optional runner
        public double RiskPercent { get; set; }           // (Buy-Stop)/Buy * 100
        public string PlanType { get; set; } = "LIMIT";   // LIMIT / BREAKOUT
        public List<string> Notes { get; set; } = new();
        public List<BuyLeg> BuyLegs { get; set; } = new();
    }

    public sealed class PositionAdvice
    {
        public string Decision { get; set; } = "HOLD";     // HOLD / EXIT / PARTIAL_EXIT / TRAIL_SL / WAIT
        public double? NewStopLoss { get; set; }           // if trailing suggested
        public double? ExitPriceHint { get; set; }         // optional
        public List<string> Reasons { get; set; } = new();
        public Dictionary<string, double> Metrics { get; set; } = new();
    }

    public sealed class RecommendationResult
    {
        public string Symbol { get; set; } = "";
        public string Action { get; set; } = "WAIT";       // BUY / AVOID / WAIT
        public string Confidence { get; set; } = "LOW";    // LOW / MEDIUM / HIGH
        public double Score { get; set; }                  // approx -10..+10

        public TradePlan? Plan { get; set; }               // present when Action=BUY (or setup)
        public PositionAdvice? Advice { get; set; }        // present when user provides entry price

        public List<string> Reasons { get; set; } = new();
        public List<string> Patterns { get; set; } = new();
        public List<PatternMatch> PatternMatches { get; set; } = new();

        // Key levels
        public List<LevelPoint> Supports { get; set; } = new();     // sorted nearest first (below price)
        public List<LevelPoint> Resistances { get; set; } = new();  // sorted nearest first (above price)

        // Convenience targets (usually next resistances from current/buy)
        public List<double> Targets { get; set; } = new();

        public Dictionary<string, double> Metrics { get; set; } = new();
        public RecommendationMeta Meta { get; set; }
    }
}
