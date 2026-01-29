namespace SampleProject.API.StockRecommendation;

public class RecommendationMeta
{
    public double RelativeVolume20 { get; set; }
    public double VolumeExpansion { get; set; }
    public double ObvSlope { get; set; }
    public double VptSlope { get; set; }
    public bool BreakoutFromStructure { get; set; }
    public int ClosesAboveBreakout { get; set; }
    public double? BreakoutLevel { get; set; }
}
