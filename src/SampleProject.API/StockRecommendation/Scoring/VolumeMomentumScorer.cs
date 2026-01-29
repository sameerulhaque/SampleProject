using SampleProject.API.StockRecommendation;

using System;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class VolumeMomentumScorer
{
    public static (int Score, string Note) Score(RecommendationResult rec)
    {
        // RVOL20 is primary
        double rvol = rec.Meta?.RelativeVolume20 ?? 0;
        double vexp = rec.Meta?.VolumeExpansion ?? 1;
        double obv = rec.Meta?.ObvSlope ?? 0;
        double vpt = rec.Meta?.VptSlope ?? 0;

        int score = 0;

        score += rvol switch
        {
            >= 2.0 => 12,
            >= 1.8 => 10,
            >= 1.4 => 7,
            >= 1.1 => 4,
            _ => 0
        };

        score += vexp switch
        {
            >= 1.4 => 5,
            >= 1.2 => 3,
            _ => 0
        };

        if (obv > 0) score += 4;
        if (vpt > 0) score += 4;

        score = Math.Clamp(score, 0, 25);
        return (score, $"rvol20={rvol:0.00}, vexp={vexp:0.00}, obvSlope={obv:0.00}, vptSlope={vpt:0.00}");
    }
}
