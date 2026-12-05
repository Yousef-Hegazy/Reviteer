using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;

namespace Reviteer.Desktop.Features.ScopedMcp;

public sealed record AuthorizedFileScope(
    string FileScopeId,
    ConversionRequest Request,
    DateTimeOffset AuthorizedAtUtc);

public sealed record AuthorizedJobBinding(
    string JobScopeId,
    string FileScopeId,
    string InternalJobId,
    string OutputPath);

public sealed record BuildApprovalRecord(
    string ApprovalToken,
    string FileScopeId,
    long Revision,
    string Fingerprint,
    bool AllowPartialExport,
    DateTimeOffset ApprovedAtUtc);

public sealed record ApplyMappingsIdempotencyRecord(
    long ExpectedRevision,
    string ExpectedFingerprint,
    McpApplyMappingsResponse Response);

/// <summary>
/// Host-owned authority for authorized file/job scopes, revision-bound user build approvals,
/// and idempotent mutation journals. Untrusted MCP callers cannot mint scopes or approvals.
/// </summary>
public sealed class McpScopeRegistry(TrustedPathGuard pathGuard)
{
    private const int MaxIdempotencyEntries = 128;
    private readonly object _gate = new();
    private readonly Dictionary<string, AuthorizedFileScope> _fileScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AuthorizedJobBinding> _jobScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BuildApprovalRecord> _approvals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApplyMappingsIdempotencyRecord> _applyIdempotency = new(StringComparer.Ordinal);
    private readonly Dictionary<string, McpStartBuildResponse> _buildIdempotency = new(StringComparer.Ordinal);
    private readonly Queue<string> _applyOrder = new();
    private readonly Queue<string> _buildOrder = new();

    public AuthorizedFileScope AuthorizeFileScope(ConversionRequest request)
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

        var scopeId = $"scope_{Guid.NewGuid():N}";
        var scope = new AuthorizedFileScope(scopeId, normalized, DateTimeOffset.UtcNow);
        lock (_gate)
        {
            _fileScopes[scopeId] = scope;
        }
        return scope;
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
            && string.Equals(Path.GetFullPath(scope.Request.OutputPath), Path.GetFullPath(activeRequest.OutputPath), StringComparison.OrdinalIgnoreCase);
    }

    public BuildApprovalRecord GrantBuildApproval(
        string fileScopeId,
        long revision,
        string fingerprint,
        bool allowPartialExport = false)
    {
        var scope = ResolveFileScope(fileScopeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

        var token = $"appr_{Guid.NewGuid():N}";
        var record = new BuildApprovalRecord(
            ApprovalToken: token,
            FileScopeId: scope.FileScopeId,
            Revision: revision,
            Fingerprint: fingerprint,
            AllowPartialExport: allowPartialExport,
            ApprovedAtUtc: DateTimeOffset.UtcNow);

        lock (_gate)
        {
            _approvals[token] = record;
        }
        return record;
    }

    public BuildApprovalRecord ValidateBuildApproval(
        string fileScopeId,
        long currentRevision,
        string currentFingerprint,
        string? approvalToken,
        bool requiresPartialExportConsent)
    {
        var validatedToken = ScopedMcpInputGuard.ValidateOpaqueId(approvalToken, "APPROVAL_REQUIRED", nameof(approvalToken));
        lock (_gate)
        {
            if (!_approvals.TryGetValue(validatedToken, out var approval)
                || !string.Equals(approval.FileScopeId, fileScopeId, StringComparison.Ordinal))
            {
                throw new McpToolException("APPROVAL_REQUIRED", "Explicit user build approval is required for this file scope.");
            }

            if (approval.Revision != currentRevision
                || !string.Equals(approval.Fingerprint, currentFingerprint, StringComparison.Ordinal))
            {
                throw new McpToolException("REVALIDATION_REQUIRED", "Build approval is stale because the reviewed revision or settings changed.");
            }

            if (requiresPartialExportConsent && !approval.AllowPartialExport)
            {
                throw new McpToolException("PARTIAL_EXPORT_APPROVAL_REQUIRED", "Explicit partial-export approval is required for unresolved items or exclusions.");
            }

            return approval;
        }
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

    public bool TryGetBuildIdempotent(
        string fileScopeId,
        long revision,
        string fingerprint,
        string idempotencyKey,
        out McpStartBuildResponse? response)
    {
        var key = $"{fileScopeId}:{revision}:{fingerprint}:{idempotencyKey}";
        lock (_gate)
        {
            return _buildIdempotency.TryGetValue(key, out response);
        }
    }

    public void RecordBuildIdempotent(
        string fileScopeId,
        long revision,
        string fingerprint,
        string idempotencyKey,
        McpStartBuildResponse response)
    {
        var key = $"{fileScopeId}:{revision}:{fingerprint}:{idempotencyKey}";
        lock (_gate)
        {
            _buildIdempotency[key] = response;
            _buildOrder.Enqueue(key);
            while (_buildIdempotency.Count > MaxIdempotencyEntries && _buildOrder.Count > 0)
            {
                var oldest = _buildOrder.Dequeue();
                if (!string.Equals(oldest, key, StringComparison.Ordinal))
                {
                    _buildIdempotency.Remove(oldest);
                }
            }
        }
    }
}
