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

/// <summary>
/// Fundamentals snapshot focused on stability/confidence for buy/sell decisions.
/// Note: all "Prev" fields are compared to the immediately previous period for the metric:
/// - Annual ratios: latest year vs previous year (from financial_data_br)
/// - EPS/Revenue/NetIncome: latest quarter vs previous quarter (from income-statement QTR when available)
/// </summary>
public sealed class FundamentalSnapshot
{
    public bool HasData { get; set; }

    // Balance-sheet / ratio health (Annual)
    public double? DebtToEquity { get; set; }
    public double? DebtToEquityPrev { get; set; }

    public double? CurrentRatio { get; set; }
    public double? CurrentRatioPrev { get; set; }

    public double? ROE { get; set; }
    public double? ROEPrev { get; set; }

    public double? NetMargin { get; set; }
    public double? NetMarginPrev { get; set; }

    // Profit momentum (Quarterly by default)
    public double? EPS { get; set; }
    public double? EPSPrev { get; set; }
    public double? EPSChangePct { get; set; }
    public string? EPSChangeTerm { get; set; } // expected: "QTR"

    public double? Revenue { get; set; }
    public double? RevenuePrev { get; set; }
    public double? RevenueChangePct { get; set; }
    public bool? RevenueStable { get; set; } // last 4 quarters not collapsing

    public double? NetIncome { get; set; }
    public double? NetIncomePrev { get; set; }
    public double? NetIncomeChangePct { get; set; }

    // Legacy (kept for backward compatibility; now mapped to EPSChangePct)
    public double? EPSYoY { get; set; }

    // Cash survivability (Annual)
    public bool? OperatingCashFlowPositive { get; set; }

    // Consistency
    public bool? EarningsStable { get; set; } // last 4 quarters EPS > 0 (when enough data)

    // derived
    public string Grade { get; set; } = "N/A"; // A/B/C/D/N-A
}
