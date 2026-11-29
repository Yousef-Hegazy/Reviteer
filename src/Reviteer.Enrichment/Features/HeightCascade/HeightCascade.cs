using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;

namespace Reviteer.Enrichment.Features.HeightCascade;

// Level IDs are retained even when another tier supplies the numeric height so the
// downstream Revit adapter can create native base and top constraints.
public sealed record HeightLevelBinding(BuildingLevel Base, BuildingLevel Top);
public sealed record HeightRequest(double? ExtractedHeightMm, double? ProfileHeightMm, HeightLevelBinding? Binding);
public sealed record ResolvedHeight(double HeightMm, HeightSourceTier SourceTier, HeightLevelBinding? Binding);

public interface IHeightCascade
{
    ResolvedHeight Resolve(HeightRequest request);
}

public sealed class HeightCascade : IHeightCascade
{
    public ResolvedHeight Resolve(HeightRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateHeight(request.ExtractedHeightMm, nameof(request.ExtractedHeightMm));
        ValidateHeight(request.ProfileHeightMm, nameof(request.ProfileHeightMm));
        if (request.Binding is { } binding)
        {
            ArgumentNullException.ThrowIfNull(binding.Base);
            ArgumentNullException.ThrowIfNull(binding.Top);
            ArgumentException.ThrowIfNullOrWhiteSpace(binding.Base.Id);
            ArgumentException.ThrowIfNullOrWhiteSpace(binding.Top.Id);
            if (binding.Base.Id == binding.Top.Id || !double.IsFinite(binding.Base.ElevationMm) ||
                !double.IsFinite(binding.Top.ElevationMm) || binding.Top.ElevationMm <= binding.Base.ElevationMm ||
                !double.IsFinite(binding.Top.ElevationMm - binding.Base.ElevationMm))
                throw new ArgumentException("Binding requires distinct levels with finite, increasing elevations.", nameof(request));
        }

        if (request.ExtractedHeightMm is { } extracted)
            return new(extracted, HeightSourceTier.Extracted, request.Binding);
        if (request.ProfileHeightMm is { } profile)
            return new(profile, HeightSourceTier.ProfileDefault, request.Binding);
        if (request.Binding is { } levels)
            return new(levels.Top.ElevationMm - levels.Base.ElevationMm, HeightSourceTier.LevelBinding, levels);
        throw new InvalidOperationException("No height source or level binding was supplied.");
    }

    private static void ValidateHeight(double? height, string parameter)
    {
        if (height is { } value && (!double.IsFinite(value) || value <= 0))
            throw new ArgumentOutOfRangeException(parameter, "Height must be finite and positive.");
    }
}

public static class HeightCascadeRegistration
{
    public static IServiceCollection AddHeightCascade(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IHeightCascade, HeightCascade>();
    }
}
