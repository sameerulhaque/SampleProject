using SampleProject.API.StockRecommendation;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class MarketRegimeScorer
{
    public static double Multiplier(MarketRegime regime, ScoringConfig cfg)
    {
        return regime switch
        {
            MarketRegime.RiskOn => 1.0,
            MarketRegime.Neutral => 0.85,
            MarketRegime.RiskOff => 0.65,
            _ => 0.90
        };
    }
}
