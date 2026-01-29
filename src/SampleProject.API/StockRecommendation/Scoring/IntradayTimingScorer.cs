using System;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class IntradayTimingScorer
{
    public static (int Score, string Note) Score(
        string decision,
        double current,
        double buyMin,
        double buyMax,
        bool distribution,
        bool absorption,
        ScoringConfig cfg)
    {
        // Base from decision
        int baseScore = decision?.Trim().ToUpperInvariant() switch
        {
            "ENTER_NOW" => 10,
            "WAIT_PULLBACK" => 4,
            "WAIT" => 0,
            "AVOID_TODAY" => -15,
            "SELL_NOW" => -15,
            _ => 0
        };

        // Only positive if in buy range (no chasing)
        bool inRange = current >= buyMin && current <= buyMax;
        if (!inRange && baseScore > 0) baseScore = 0;

        // Distribution should penalize entries
        if (distribution) baseScore -= 7;

        // Absorption can slightly help if in range
        if (absorption && inRange) baseScore += 2;

        baseScore = Math.Clamp(baseScore, cfg.IntradayMin, cfg.IntradayMax);
        return (baseScore, $"decision={decision}, inRange={inRange}, dist={distribution}, abs={absorption}");
    }
}
