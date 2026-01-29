using System;

namespace SampleProject.API.StockRecommendation
{
    public enum PatternType
    {
        HeadAndShoulders,
        InverseHeadAndShoulders,
        DoubleTop,
        DoubleBottom,
        TriangleAscending,
        TriangleDescending,
        TriangleSymmetrical,
        Flag,
        Pennant,
        CupAndHandle,
        RisingWedge,
        FallingWedge,
        RisingChannel
    }

    public enum PatternClass
    {
        Continuation,
        Reversal,
        Bilateral
    }

    public sealed record PatternMatch(
        PatternType Type,
        PatternClass Class,
        double Confidence,           // 0..1 heuristic confidence
        DateTimeOffset? Start = null,
        DateTimeOffset? End = null,
        double? Level1 = null,       // neckline/resistance/support
        double? Level2 = null,       // optional second level
        string? Note = null
    );
}
