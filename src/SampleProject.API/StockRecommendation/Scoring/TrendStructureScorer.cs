using SampleProject.API.StockRecommendation;
using System;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class TrendStructureScorer
{
    public static (int Score, string Note) Score(RecommendationResult rec)
    {
        // Use rec.Score and breakout metric as proxy for structure.
        int s = 0;

        bool breakoutWithVol = rec.Metrics.TryGetValue("breakoutWithVol", out var brk) && brk == 1;

        if (breakoutWithVol) s += 6;

        if (rec.Score >= 7) s += 9;
        else if (rec.Score >= 4) s += 6;
        else if (rec.Score >= 1) s += 3;

        s = Math.Clamp(s, 0, 15);
        return (s, $"baseScore={rec.Score:0.0}, breakoutWithVol={breakoutWithVol}");
    }
}
