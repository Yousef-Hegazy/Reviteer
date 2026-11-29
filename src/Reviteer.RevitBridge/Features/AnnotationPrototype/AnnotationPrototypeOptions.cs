namespace Reviteer.RevitBridge.Features.AnnotationPrototype;

/// <summary>
/// Configuration options for chained Revit dimension line construction
/// and bounding-box collision-checked tag placement.
/// </summary>
public sealed class AnnotationPrototypeOptions
{
    /// <summary>
    /// Default perpendicular offset (in mm) from plan bounds to the innermost dimension chain.
    /// </summary>
    public const double DefaultFirstChainOffsetMm = 1200.0;

    /// <summary>
    /// Default perpendicular spacing (in mm) between parallel tiered dimension chains.
    /// </summary>
    public const double DefaultChainTierSpacingMm = 800.0;

    /// <summary>
    /// Default minimum distance (in mm) between consecutive dimension reference stations.
    /// References closer than this threshold are deduplicated to satisfy Revit's non-zero segment requirement.
    /// </summary>
    public const double DefaultMinSegmentLengthMm = 10.0;

    /// <summary>
    /// Default minimum clearance margin (in mm) enforced around placed tag bounding boxes.
    /// </summary>
    public const double DefaultTagPaddingMm = 120.0;

    /// <summary>
    /// Default radial step increment (in mm) used when probing collision-free tag offsets.
    /// </summary>
    public const double DefaultRadialStepMm = 250.0;

    /// <summary>
    /// Default maximum number of concentric search rings probed before falling back to minimum-overlap placement.
    /// </summary>
    public const int DefaultMaxSearchRings = 8;

    /// <summary>
    /// Default displacement distance (in mm) above which a tag requests a Revit leader.
    /// </summary>
    public const double DefaultLeaderThresholdMm = 150.0;

    /// <summary>
    /// Perpendicular offset (in mm) from plan bounds to the first dimension chain tier.
    /// </summary>
    public double FirstChainOffsetMm { get; set; } = DefaultFirstChainOffsetMm;

    /// <summary>
    /// Perpendicular spacing (in mm) between parallel dimension chain tiers.
    /// </summary>
    public double ChainTierSpacingMm { get; set; } = DefaultChainTierSpacingMm;

    /// <summary>
    /// Minimum segment length (in mm) between adjacent references in a chained dimension.
    /// </summary>
    public double MinSegmentLengthMm { get; set; } = DefaultMinSegmentLengthMm;

    /// <summary>
    /// Clearance padding (in mm) added around each tag and obstacle bounding box during collision checks.
    /// </summary>
    public double TagPaddingMm { get; set; } = DefaultTagPaddingMm;

    /// <summary>
    /// Radial step (in mm) between concentric collision-avoidance search rings.
    /// </summary>
    public double RadialStepMm { get; set; } = DefaultRadialStepMm;

    /// <summary>
    /// Maximum number of concentric search rings explored during tag collision avoidance.
    /// </summary>
    public int MaxSearchRings { get; set; } = DefaultMaxSearchRings;

    /// <summary>
    /// Whether displaced tags should enable leaders once displacement reaches <see cref="LeaderThresholdMm"/>.
    /// </summary>
    public bool EnableLeaderOnDisplacedTag { get; set; } = true;

    /// <summary>
    /// Minimum displacement distance (in mm) before enabling a tag leader.
    /// </summary>
    public double LeaderThresholdMm { get; set; } = DefaultLeaderThresholdMm;

    internal void Validate()
    {
        if (!double.IsFinite(FirstChainOffsetMm) || FirstChainOffsetMm < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(FirstChainOffsetMm),
                FirstChainOffsetMm,
                "FirstChainOffsetMm must be finite and non-negative.");
        }

        if (!double.IsFinite(ChainTierSpacingMm) || ChainTierSpacingMm <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ChainTierSpacingMm),
                ChainTierSpacingMm,
                "ChainTierSpacingMm must be finite and positive.");
        }

        if (!double.IsFinite(MinSegmentLengthMm) || MinSegmentLengthMm <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MinSegmentLengthMm),
                MinSegmentLengthMm,
                "MinSegmentLengthMm must be finite and positive.");
        }

        if (!double.IsFinite(TagPaddingMm) || TagPaddingMm < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(TagPaddingMm),
                TagPaddingMm,
                "TagPaddingMm must be finite and non-negative.");
        }

        if (!double.IsFinite(RadialStepMm) || RadialStepMm <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RadialStepMm),
                RadialStepMm,
                "RadialStepMm must be finite and positive.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSearchRings);

        if (!double.IsFinite(LeaderThresholdMm) || LeaderThresholdMm < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(LeaderThresholdMm),
                LeaderThresholdMm,
                "LeaderThresholdMm must be finite and non-negative.");
        }
    }
}
