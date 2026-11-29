using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;

namespace Reviteer.Enrichment.Features.ComplianceAdvisories;

public enum StreetOrientation
{
    South,
    North,
    East,
    West
}

public sealed record ComplianceEvaluationRequest
{
    public required FirmProfile Profile { get; init; }
    public required SemanticBuildingModel Model { get; init; }
    public IReadOnlyList<Point2>? SiteBoundary { get; init; }
    public StreetOrientation FrontStreetOrientation { get; init; } = StreetOrientation.South;
    public bool IncludeMissingSiteContextAdvisory { get; init; } = true;
}

public interface IComplianceAdvisoryEvaluator
{
    Task<ComplianceAdvisoryReport> EvaluateAsync(
        ComplianceEvaluationRequest request,
        CancellationToken cancellationToken = default);
}

public static class ComplianceAdvisoriesRegistration
{
    public static IServiceCollection AddComplianceAdvisories(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IComplianceAdvisoryEvaluator, ComplianceAdvisoryEvaluator>();
    }
}
