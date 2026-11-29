using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class ExecutionHostFailureAndDialogTests
{
    [Fact]
    public void EmptyFailureListReturnsContinueWithoutRecording()
    {
        var sink = new InMemoryFailureCaptureSink();
        var processor = CreateProcessor(sink);
        var accessor = new FakeFailureOperations();

        var outcome = processor.ProcessFailures(accessor);

        Assert.Equal(RevitFailureOutcome.Continue, outcome);
        Assert.Empty(sink.GetRecords());
    }

    [Fact]
    public void WarningsAreDeletedDeterministicallyAndRecordedInSortedOrder()
    {
        var sink = new InMemoryFailureCaptureSink();
        var processor = CreateProcessor(sink);
        var guidB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var guidA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        var warningB = new FailureMessageDescriptor(
            guidB,
            RevitFailureSeverity.Warning,
            "Overlapping walls",
            [102L, 103L],
            HasResolutions: false);

        var warningA = new FailureMessageDescriptor(
            guidA,
            RevitFailureSeverity.Warning,
            "Room tag outside room",
            [205L],
            HasResolutions: false);

        var accessor = new FakeFailureOperations(warningB, warningA);

        var outcome = processor.ProcessFailures(accessor);

        Assert.Equal(RevitFailureOutcome.Continue, outcome);
        Assert.Equal(2, accessor.DeletedWarnings.Count);

        var records = sink.GetRecords();
        Assert.Equal(2, records.Count);
        Assert.Equal(guidA, records[0].DefinitionId);
        Assert.Equal(FailureDisposition.DeletedWarning, records[0].Disposition);
        Assert.Equal(guidB, records[1].DefinitionId);
        Assert.Equal(FailureDisposition.DeletedWarning, records[1].Disposition);
    }

    [Fact]
    public void WarningsArePreservedWhenSuppressWarningsDisabled()
    {
        var sink = new InMemoryFailureCaptureSink();
        var processor = CreateProcessor(sink, new ExecutionHostOptions { SuppressWarnings = false });
        var warning = new FailureMessageDescriptor(
            Guid.NewGuid(),
            RevitFailureSeverity.Warning,
            "Slightly off axis",
            [11L],
            HasResolutions: false);

        var accessor = new FakeFailureOperations(warning);

        var outcome = processor.ProcessFailures(accessor);

        Assert.Equal(RevitFailureOutcome.Continue, outcome);
        Assert.Empty(accessor.DeletedWarnings);
        var record = Assert.Single(sink.GetRecords());
        Assert.Equal(FailureDisposition.Ignored, record.Disposition);
    }

    [Fact]
    public void ResolvableErrorResolvesUpToPassLimitThenRollsBack()
    {
        var sink = new InMemoryFailureCaptureSink();
        var processor = CreateProcessor(sink, new ExecutionHostOptions { MaxResolutionPasses = 2 });

        var resolvableError = new FailureMessageDescriptor(
            Guid.NewGuid(),
            RevitFailureSeverity.Error,
            "Cannot join wall ends",
            [501L, 502L],
            HasResolutions: true,
            DefaultResolutionCaption: "Unjoin Elements");

        var accessor = new FakeFailureOperations(resolvableError);

        Assert.Equal(RevitFailureOutcome.ProceedWithCommit, processor.ProcessFailures(accessor));
        Assert.Equal(1, processor.ResolutionPassCount);
        Assert.Equal(RevitFailureOutcome.ProceedWithCommit, processor.ProcessFailures(accessor));
        Assert.Equal(2, processor.ResolutionPassCount);

        // Pass 3 exceeds MaxResolutionPasses = 2 -> guard forces rollback to avoid infinite loop.
        Assert.Equal(RevitFailureOutcome.ProceedWithRollBack, processor.ProcessFailures(accessor));
        Assert.Equal(2, accessor.ResolvedFailures.Count);

        var records = sink.GetRecords();
        Assert.Equal(3, records.Count);
        Assert.Equal(FailureDisposition.ResolvedError, records[0].Disposition);
        Assert.Equal("Unjoin Elements", records[0].ResolutionCaption);
        Assert.Equal(FailureDisposition.ResolvedError, records[1].Disposition);
        Assert.Equal(FailureDisposition.RolledBack, records[2].Disposition);

        processor.ResetPassCount();
        Assert.Equal(0, processor.ResolutionPassCount);
    }

    [Fact]
    public void UnresolvableErrorOrCorruptionAlwaysRollsBackEvenWithWarningsPresent()
    {
        var sink = new InMemoryFailureCaptureSink();
        var processor = CreateProcessor(sink);

        var warning = new FailureMessageDescriptor(
            Guid.NewGuid(),
            RevitFailureSeverity.Warning,
            "Duplicate mark",
            [10L],
            HasResolutions: false);

        var unresolvableError = new FailureMessageDescriptor(
            Guid.NewGuid(),
            RevitFailureSeverity.Error,
            "Invalid wall curve",
            [20L],
            HasResolutions: false);

        var accessor = new FakeFailureOperations(warning, unresolvableError);

        var outcome = processor.ProcessFailures(accessor);

        Assert.Equal(RevitFailureOutcome.ProceedWithRollBack, outcome);
        Assert.Single(accessor.DeletedWarnings);

        var records = sink.GetRecords();
        Assert.Equal(2, records.Count);
        Assert.Equal(FailureDisposition.RolledBack, records[0].Disposition);
        Assert.Equal(FailureDisposition.DeletedWarning, records[1].Disposition);

        var corruptionAccessor = new FakeFailureOperations(new FailureMessageDescriptor(
            Guid.NewGuid(),
            RevitFailureSeverity.DocumentCorruption,
            "Corrupt element graph",
            [999L],
            HasResolutions: true,
            DefaultResolutionCaption: "ShouldNotAutoResolve"));

        Assert.Equal(RevitFailureOutcome.ProceedWithRollBack, processor.ProcessFailures(corruptionAccessor));
        Assert.Empty(corruptionAccessor.ResolvedFailures);
    }

    [Fact]
    public void DialogSuppressionPolicyRecordsAndOverridesWhenEnabled()
    {
        var sink = new InMemoryDialogCaptureSink();
        var policy = new RevitDialogSuppressionPolicy(
            new ExecutionHostOptions { SuppressDialogs = true, DefaultDialogResult = 8 },
            sink,
            NullLogger<RevitDialogSuppressionPolicy>.Instance);

        var decision = policy.Evaluate("TaskDialog_Missing_Link", "Link not found", isTaskDialog: true);

        Assert.True(decision.ShouldSuppress);
        Assert.Equal(8, decision.OverrideResult);

        var record = Assert.Single(sink.GetRecords());
        Assert.Equal("TaskDialog_Missing_Link", record.DialogId);
        Assert.Equal("Link not found", record.Message);
        Assert.True(record.IsTaskDialog);
        Assert.Equal(8, record.OverrideResult);

        var disabledPolicy = new RevitDialogSuppressionPolicy(
            new ExecutionHostOptions { SuppressDialogs = false },
            sink,
            NullLogger<RevitDialogSuppressionPolicy>.Instance);

        var disabledDecision = disabledPolicy.Evaluate("Dialog_Ignored", null, isTaskDialog: false);
        Assert.False(disabledDecision.ShouldSuppress);
        Assert.Single(sink.GetRecords());
    }

    private static RevitFailureProcessor CreateProcessor(
        IFailureCaptureSink sink,
        ExecutionHostOptions? options = null)
        => new(
            options ?? new ExecutionHostOptions(),
            sink,
            NullLogger<RevitFailureProcessor>.Instance);

    private sealed class FakeFailureOperations(params FailureMessageDescriptor[] messages) : IFailureOperations
    {
        public List<FailureMessageDescriptor> DeletedWarnings { get; } = [];

        public List<FailureMessageDescriptor> ResolvedFailures { get; } = [];

        public IReadOnlyList<FailureMessageDescriptor> GetFailureMessages() => messages;

        public void DeleteWarning(FailureMessageDescriptor failure) => DeletedWarnings.Add(failure);

        public void ResolveFailure(FailureMessageDescriptor failure) => ResolvedFailures.Add(failure);
    }
}
