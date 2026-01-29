namespace SampleProject.API.StockRecommendation;

public enum MarketRegime
{
    Unknown = 0,
    RiskOn = 1,
    Neutral = 2,
    RiskOff = 3
}

public enum SectorHealth
{
    Unknown = 0,
    Leading = 1,
    Neutral = 2,
    Lagging = 3
}

public sealed class FundamentalSnapshot
{
    public bool HasData { get; set; }
    public double? DebtToEquity { get; set; }
    public double? DebtToEquityPrev { get; set; }
    public double? CurrentRatio { get; set; }
    public double? ROE { get; set; }
    public double? NetMargin { get; set; }
    public double? EPSYoY { get; set; } // year over year
    public bool? OperatingCashFlowPositive { get; set; }
    public bool? EarningsStable { get; set; }

    // derived
    public string Grade { get; set; } = "N/A"; // A/B/C/D/N-A
}
