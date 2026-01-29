using SampleProject.API.StockRecommendation;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class SectorHealthScorer
{
    public static double Multiplier(SectorHealth sector, ScoringConfig cfg)
    {
        return sector switch
        {
            SectorHealth.Leading => 1.05,
            SectorHealth.Neutral => 1.0,
            SectorHealth.Lagging => 0.85,
            _ => 0.95
        };
    }
}
