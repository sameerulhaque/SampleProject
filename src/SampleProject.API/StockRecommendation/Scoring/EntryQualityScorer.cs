using SampleProject.API.StockRecommendation;

using System;
using System.Collections.Generic;
using System.Linq;

namespace SampleProject.API.StockRecommendation.Scoring;

public static class EntryQualityScorer
{
    public static (int Score, string Note) Score(
        double current,
        double buyMin,
        double buyMax,
        double stopLoss,
        List<double> targets,
        List<LevelPoint> supports,
        List<LevelPoint> resistances,
        ScoringConfig cfg)
    {
        // Core PSX rule: if buy range not achievable (above price), heavy penalty
        if (buyMin <= 0 || buyMax <= 0 || buyMin > buyMax)
            return (0, "No buy range");

        // Achievability: closer to range => higher
        double distToRangePct = 0;
        if (current < buyMin) distToRangePct = (buyMin - current) / current * 100.0;
        else if (current > buyMax) distToRangePct = (current - buyMax) / current * 100.0;

        int ach = distToRangePct switch
        {
            <= 0.25 => 18,
            <= 0.75 => 14,
            <= 1.50 => 9,
            <= 3.00 => 4,
            _ => 0
        };

        // Risk / Reward quality
        double entry = (buyMin + buyMax) / 2.0;
        double t1 = targets.Count > 0 ? targets[0] : 0;
        double risk = entry - stopLoss;
        double reward = t1 - entry;
        double rr = (risk > 0 && reward > 0) ? reward / risk : 0;

        int rrScore = rr switch
        {
            >= 3.0 => 12,
            >= 2.0 => 9,
            >= 1.5 => 6,
            >= 1.2 => 3,
            _ => 0
        };

        // Support proximity bonus (buying near support is safer)
        var nearestSupport = supports
            .Where(s => s.Price > 0 && s.Price <= current)
            .OrderByDescending(s => s.Price)
            .FirstOrDefault();

        int supportBonus = 0;
        if (nearestSupport != null)
        {
            double distPct = (current - nearestSupport.Price) / current * 100.0;
            supportBonus = distPct <= 1.5 ? 8 : distPct <= 3 ? 4 : 0;
        }

        // Resistance proximity penalty (do NOT buy near resistance)
        var nearestRes = resistances
            .Where(r => r.Price > 0 && r.Price >= current)
            .OrderBy(r => r.Price)
            .FirstOrDefault();

        int resPenalty = 0;
        if (nearestRes != null)
        {
            double distPct = (nearestRes.Price - current) / current * 100.0;
            if (distPct <= cfg.NearResistancePct) resPenalty = 15;
            else if (distPct <= 2.0) resPenalty = 7;
        }

        int total = ach + rrScore + supportBonus - resPenalty;
        total = Math.Clamp(total, 0, cfg.EntryQualityMax);

        return (total, $"ach={ach}, rr={rr:0.00}({rrScore}), sup+={supportBonus}, res-={resPenalty}");
    }
}
