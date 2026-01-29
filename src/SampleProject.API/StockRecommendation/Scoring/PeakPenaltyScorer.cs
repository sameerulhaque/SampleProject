using SampleProject.API.StockRecommendation;

using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class PeakPenaltyScorer
{
    public static int Score(double price, List<LevelPoint> resistances, ScoringConfig cfg)
    {
        if (resistances == null || resistances.Count == 0) return 0;

        var nearest = resistances.Where(r => r.Price >= price).OrderBy(r => r.Price).FirstOrDefault();
        if (nearest == null) return 0;

        double distPct = (nearest.Price - price) / price * 100.0;

        // If very close to resistance, penalize strongly
        if (distPct <= 0.5) return 25;
        if (distPct <= 1.0) return 18;
        if (distPct <= 2.0) return 10;
        return 0;
    }
}
