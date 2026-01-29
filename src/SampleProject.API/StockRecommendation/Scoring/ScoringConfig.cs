namespace SampleProject.API.StockRecommendation.Scoring;

public sealed class ScoringConfig
{
    // STEP 1 (0–40)
    public int EntryQualityMax { get; set; } = 40;

    // STEP 2 (0–25)
    public int VolumeMomentumMax { get; set; } = 25;

    // STEP 3 (0–15)
    public int TrendStructureMax { get; set; } = 15;

    // STEP 4 (−15 to +10)
    public int IntradayMin { get; set; } = -15;
    public int IntradayMax { get; set; } = 10;

    // STEP 5 multiplier
    public double MarketMultMin { get; set; } = 0.65;
    public double MarketMultMax { get; set; } = 1.00;

    // STEP 6 multiplier
    public double SectorMultMin { get; set; } = 0.85;
    public double SectorMultMax { get; set; } = 1.05;

    // STEP 7 (−20 to +10)
    public int FundamentalMin { get; set; } = -20;
    public int FundamentalMax { get; set; } = 10;

    // Practical thresholds
    public double NearResistancePct { get; set; } = 1.2;
    public double PeakPenaltyStartPct { get; set; } = 2.0;
    public int PeakPenaltyMax { get; set; } = 25;

    public static ScoringConfig Default => new();
}
