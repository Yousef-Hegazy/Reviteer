using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;

namespace Reviteer.Desktop.Features.ScopedMcp;

public sealed record AuthorizedFileScope(
    string FileScopeId,
    ConversionRequest Request,
    DateTimeOffset AuthorizedAtUtc,
    string? IntentId = null);

public sealed record AuthorizedJobBinding(
    string JobScopeId,
    string FileScopeId,
    string InternalJobId,
    string OutputPath);

public sealed record BuildApprovalRecord(
    string ApprovalToken,
    string FileScopeId,
    string IntentId,
    long Revision,
    string Fingerprint,
    bool OverwriteExisting,
    bool AllowPartialExport,
    DateTimeOffset ApprovedAtUtc,
    bool Consumed = false);

public sealed record ApplyMappingsIdempotencyRecord(
    long ExpectedRevision,
    string ExpectedFingerprint,
    McpApplyMappingsResponse Response);

/// <summary>
/// Host-owned authority for authorized file/job scopes, revision-bound user build approvals,
/// and idempotent mutation journals. Untrusted MCP callers cannot mint scopes or approvals.
/// </summary>
public sealed partial class McpScopeRegistry(TrustedPathGuard pathGuard)
{
    private const int MaxIdempotencyEntries = 128;
    private readonly object _gate = new();
    private readonly Dictionary<string, AuthorizedFileScope> _fileScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _intentScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AuthorizedJobBinding> _jobScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApplyMappingsIdempotencyRecord> _applyIdempotency = new(StringComparer.Ordinal);
    private readonly Queue<string> _applyOrder = new();

    public AuthorizedFileScope AuthorizeFileScope(ConversionRequest request) => AuthorizeFileScope(request, intentId: null);

    public AuthorizedFileScope AuthorizeFileScope(ConversionRequest request, string? intentId)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CadPaths is null || request.CadPaths.Count == 0)
        {
            throw new ArgumentException("At least one CAD path is required.", nameof(request));
        }

        var validatedCad = request.CadPaths.Select(p => pathGuard.Validate(p, PipelineFileRole.Cad)).ToArray();
        var validatedProfile = pathGuard.Validate(request.ProfilePath, PipelineFileRole.Profile);
        var validatedTemplate = request.TemplatePath is null ? null : pathGuard.Validate(request.TemplatePath, PipelineFileRole.Template);
        var validatedOutput = pathGuard.Validate(request.OutputPath, PipelineFileRole.Output);

        var normalized = request with
        {
            CadPaths = validatedCad,
            ProfilePath = validatedProfile,
            TemplatePath = validatedTemplate,
            OutputPath = validatedOutput
        };

        var validatedIntentId = string.IsNullOrWhiteSpace(intentId)
            ? null
            : ScopedMcpInputGuard.ValidateOpaqueId(intentId, "INVALID_INTENT", nameof(intentId));
        lock (_gate)
        {
            if (validatedIntentId is not null && _intentScopes.TryGetValue(validatedIntentId, out var existingScopeId)
                && _fileScopes.TryGetValue(existingScopeId, out var existingScope))
            {
                if (!MatchesScopeRequest(existingScope.Request, normalized))
                {
                    throw new McpToolException("INTENT_SCOPE_CONFLICT", "The intent is already bound to a different reviewed file or output scope.");
                }

                return existingScope;
            }

            var scopeId = $"scope_{Guid.NewGuid():N}";
            var scope = new AuthorizedFileScope(scopeId, normalized, DateTimeOffset.UtcNow, validatedIntentId);
            _fileScopes[scopeId] = scope;
            if (validatedIntentId is not null)
            {
                _intentScopes[validatedIntentId] = scopeId;
            }

            return scope;
        }
    }

    /// <summary>
    /// Re-points every scope that matched the previously active request to a new (path-guarded) output and revokes
    /// build approvals for those scopes, because an overwrite approval is bound to the old output file.
    /// </summary>
    public string ValidateOutput(string outputPath) => pathGuard.Validate(outputPath, PipelineFileRole.Output);

    public string RetargetOutput(ConversionRequest previousActive, string outputPath)
    {
        var validated = pathGuard.Validate(outputPath, PipelineFileRole.Output);
        lock (_gate)
        {
            foreach (var (id, scope) in _fileScopes.ToArray())
            {
                if (!MatchesActiveRequest(scope, previousActive)) continue;
                _fileScopes[id] = scope with { Request = scope.Request with { OutputPath = validated } };
                foreach (var token in _approvals.Where(item => item.Value.FileScopeId == id).Select(item => item.Key).ToArray())
                {
                    _approvals.Remove(token);
                    foreach (var key in _approvalByReview.Where(item => item.Value == token).Select(item => item.Key).ToArray())
                        _approvalByReview.Remove(key);
                }
            }
        }
        return validated;
    }

    public AuthorizedFileScope ResolveFileScope(string? fileScopeId)
    {
        var validatedId = ScopedMcpInputGuard.ValidateOpaqueId(fileScopeId, "UNAUTHORIZED_SCOPE", nameof(fileScopeId));
        lock (_gate)
        {
            if (!_fileScopes.TryGetValue(validatedId, out var scope))
            {
                throw new McpToolException("UNAUTHORIZED_SCOPE", $"File scope '{validatedId}' is not authorized.");
            }
            return scope;
        }
    }

    public static bool MatchesActiveRequest(AuthorizedFileScope scope, ConversionRequest activeRequest)
    {
        if (scope.Request.CadPaths.Count != activeRequest.CadPaths.Count)
        {
            return false;
        }

        var scopeCad = scope.Request.CadPaths.Select(Path.GetFullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
        var activeCad = activeRequest.CadPaths.Select(Path.GetFullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
        if (!scopeCad.SequenceEqual(activeCad, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(Path.GetFullPath(scope.Request.ProfilePath), Path.GetFullPath(activeRequest.ProfilePath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFullPath(scope.Request.OutputPath), Path.GetFullPath(activeRequest.OutputPath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(scope.Request.TemplatePath is null ? null : Path.GetFullPath(scope.Request.TemplatePath),
                activeRequest.TemplatePath is null ? null : Path.GetFullPath(activeRequest.TemplatePath), StringComparison.OrdinalIgnoreCase)
            && scope.Request.ArabicCadNormalization == activeRequest.ArabicCadNormalization
            && scope.Request.RequireCoordinateAlignment == activeRequest.RequireCoordinateAlignment;
    }

    public AuthorizedFileScope ResolveIntentScope(string? intentId)
    {
        var validatedId = ScopedMcpInputGuard.ValidateOpaqueId(intentId, "UNAUTHORIZED_SCOPE", nameof(intentId));
        lock (_gate)
        {
            if (!_intentScopes.TryGetValue(validatedId, out var fileScopeId)
                || !_fileScopes.TryGetValue(fileScopeId, out var scope))
            {
                throw new McpToolException("UNAUTHORIZED_SCOPE", "No local file scope is bound to this intent.");
            }

            return scope;
        }
    }

    private static bool MatchesScopeRequest(ConversionRequest existing, ConversionRequest next)
    {
        var existingCad = existing.CadPaths.Select(Path.GetFullPath).OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
        var nextCad = next.CadPaths.Select(Path.GetFullPath).OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
        return existingCad.SequenceEqual(nextCad, StringComparer.OrdinalIgnoreCase)
            && string.Equals(Path.GetFullPath(existing.ProfilePath), Path.GetFullPath(next.ProfilePath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFullPath(existing.OutputPath), Path.GetFullPath(next.OutputPath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.TemplatePath is null ? null : Path.GetFullPath(existing.TemplatePath),
                next.TemplatePath is null ? null : Path.GetFullPath(next.TemplatePath), StringComparison.OrdinalIgnoreCase)
            && existing.ArabicCadNormalization == next.ArabicCadNormalization
            && existing.RequireCoordinateAlignment == next.RequireCoordinateAlignment;
    }

    public AuthorizedJobBinding RegisterJob(string fileScopeId, string internalJobId, string outputPath)
    {
        var jobScopeId = $"job_{Guid.NewGuid():N}";
        var binding = new AuthorizedJobBinding(jobScopeId, fileScopeId, internalJobId, outputPath);
        lock (_gate)
        {
            _jobScopes[jobScopeId] = binding;
        }
        return binding;
    }

    public string? FindLatestInternalJobId(string? fileScopeId)
    {
        if (string.IsNullOrWhiteSpace(fileScopeId))
        {
            return null;
        }

        lock (_gate)
        {
            return _jobScopes.Values
                .LastOrDefault(b => string.Equals(b.FileScopeId, fileScopeId, StringComparison.Ordinal))
                ?.InternalJobId;
        }
    }

    public AuthorizedJobBinding ResolveJobScope(string? jobScopeId)
    {
        var validatedId = ScopedMcpInputGuard.ValidateOpaqueId(jobScopeId, "UNAUTHORIZED_JOB", nameof(jobScopeId));
        lock (_gate)
        {
            if (!_jobScopes.TryGetValue(validatedId, out var binding))
            {
                throw new McpToolException("UNAUTHORIZED_JOB", $"Job scope '{validatedId}' is not authorized.");
            }
            return binding;
        }
    }

    public bool TryGetApplyIdempotent(string fileScopeId, string idempotencyKey, out ApplyMappingsIdempotencyRecord? record)
    {
        var key = $"{fileScopeId}:{idempotencyKey}";
        lock (_gate)
        {
            return _applyIdempotency.TryGetValue(key, out record);
        }
    }

    public void RecordApplyIdempotent(
        string fileScopeId,
        string idempotencyKey,
        long expectedRevision,
        string expectedFingerprint,
        McpApplyMappingsResponse response)
    {
        var key = $"{fileScopeId}:{idempotencyKey}";
        lock (_gate)
        {
            _applyIdempotency[key] = new ApplyMappingsIdempotencyRecord(expectedRevision, expectedFingerprint, response);
            _applyOrder.Enqueue(key);
            while (_applyIdempotency.Count > MaxIdempotencyEntries && _applyOrder.Count > 0)
            {
                var oldest = _applyOrder.Dequeue();
                if (!string.Equals(oldest, key, StringComparison.Ordinal))
                {
                    _applyIdempotency.Remove(oldest);
                }
            }
        }
    }

}
