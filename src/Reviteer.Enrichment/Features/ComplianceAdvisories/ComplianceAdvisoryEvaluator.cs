using Reviteer.Contracts;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Enrichment.Features.ComplianceAdvisories;

public sealed class ComplianceAdvisoryEvaluator : IComplianceAdvisoryEvaluator
{
    public Task<ComplianceAdvisoryReport> EvaluateAsync(
        ComplianceEvaluationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Profile);
        ArgumentNullException.ThrowIfNull(request.Model);
        FirmProfileValidator.Validate(request.Profile);

        return Task.Run(() => Evaluate(request, cancellationToken), cancellationToken);
    }

    private static ComplianceAdvisoryReport Evaluate(
        ComplianceEvaluationRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var profile = request.Profile;
        var model = request.Model;
        var rules = profile.ComplianceAdvisories;
        if (rules is null)
        {
            return new ComplianceAdvisoryReport(
                profile.Name,
                "None",
                [],
                new ComplianceAdvisoryMetrics(null, null, null, null, null, null, null, null));
        }

        var advisories = new List<ComplianceAdvisory>();
        var orderedLevels = model.Levels.OrderBy(l => l.ElevationMm).ToArray();
        var groundLevel = orderedLevels.FirstOrDefault(l => l.ElevationMm >= 0) ?? orderedLevels.FirstOrDefault();

        var groundFloorHeight = ComplianceRuleChecks.EvaluateGroundFloorHeight(
            profile, orderedLevels, groundLevel, rules, advisories);
        cancellationToken.ThrowIfCancellationRequested();

        var (minHabitableCeiling, minWetCeiling) = ComplianceRuleChecks.EvaluateCeilings(
            profile, model, rules, advisories);
        cancellationToken.ThrowIfCancellationRequested();

        var minBedroomArea = ComplianceRuleChecks.EvaluateBedrooms(model, rules, advisories);
        cancellationToken.ThrowIfCancellationRequested();

        var swWwr = ComplianceRuleChecks.EvaluateSouthWestWwr(model, groundLevel, rules, advisories);
        cancellationToken.ThrowIfCancellationRequested();

        var (frontSetback, sideRearSetback, groundCoverage) = ComplianceSiteAndEnvelopeChecks.EvaluateSetbacksAndCoverage(
            request, model, groundLevel, rules, advisories);
        cancellationToken.ThrowIfCancellationRequested();

        ComplianceSiteAndEnvelopeChecks.EvaluateExteriorWallInsulation(profile, model, rules, advisories);
        ComplianceSiteAndEnvelopeChecks.EvaluateNajdiParapets(profile, model, rules, advisories);

        var sorted = advisories
            .OrderBy(a => a.RuleCode, StringComparer.Ordinal)
            .ToArray();

        return new ComplianceAdvisoryReport(
            profile.Name,
            rules.CodeReference,
            sorted,
            new ComplianceAdvisoryMetrics(
                groundFloorHeight,
                minHabitableCeiling,
                minWetCeiling,
                minBedroomArea,
                swWwr,
                frontSetback,
                sideRearSetback,
                groundCoverage));
    }
}
