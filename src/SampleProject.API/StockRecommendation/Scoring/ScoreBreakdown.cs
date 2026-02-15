namespace SampleProject.API.StockRecommendation.Scoring;

public sealed record ScoreBreakdown(
    int EntryQuality,
    int VolumeMomentum,
    int TrendStructure,
    int IntradayTiming,
    double MarketMultiplier,
    double SectorMultiplier,
    //int FundamentalAdjustment,
    int PeakPenalty,
    int RawTotal,
    int FinalScore,
    string NotesJson
);
