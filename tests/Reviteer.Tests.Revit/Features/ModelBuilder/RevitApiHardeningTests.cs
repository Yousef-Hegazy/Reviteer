using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Xunit;

namespace Reviteer.Tests.Revit.Features.ModelBuilder;

public sealed class RevitApiHardeningTests
{
    [Theory]
    [InlineData("Level\\1", "Level 1")]
    [InlineData("Basic: Wall {200}", "Basic Wall 200")]
    [InlineData("Grid [A]|B;C<D>E?F`G~H", "Grid A B C D E F G H")]
    [InlineData("Room\r\n101\tNorth", "Room 101 North")]
    [InlineData("  \\ : { } [ ] | ; < > ? ` ~  ", "")]
    public void SanitizeRevitNameStripsAllForbiddenCharactersAndControlChars(string raw, string expected)
    {
        var sanitized = ElementNameResolver.SanitizeRevitName(raw);
        Assert.Equal(expected, sanitized);
        if (sanitized.Length > 0)
        {
            Assert.True(ElementNameResolver.IsValidRevitName(sanitized));
        }

        Assert.False(ElementNameResolver.IsValidRevitName(raw));
    }

    [Fact]
    public void ResolveUniqueNameAndResolveLevelSanitizeForbiddenNamesBeforeCollisionCheck()
    {
        var used = new HashSet<string>(["Level 1"], StringComparer.OrdinalIgnoreCase);
        var unique = ElementNameResolver.ResolveUniqueName("Level: [1]\n", used, fallbackPrefix: "Level");
        Assert.Equal("Level 1-2", unique);
        Assert.True(ElementNameResolver.IsValidRevitName(unique));

        var fallbackOnly = ElementNameResolver.ResolveUniqueName("{[|]}?", used, fallbackPrefix: "Grid\\");
        Assert.Equal("Grid1", fallbackOnly);
        Assert.True(ElementNameResolver.IsValidRevitName(fallbackOnly));

        var existingLevels = new[] { new ExistingLevelSnapshot(1, "Level 1", 0.0) };
        var levelRes = ElementNameResolver.ResolveLevel("Level {2}?", 10.0, existingLevels, used, new HashSet<long>());
        Assert.Equal("Level 2", levelRes.ResolvedName);
        Assert.True(ElementNameResolver.IsValidRevitName(levelRes.ResolvedName));
    }

    [Fact]
    public void PlanWallAndColumnConstraintsHandleInvertedLevelsAndZeroHeightsSafely()
    {
        var levels = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["lvl-1"] = 0.0,
            ["lvl-2"] = 10.0,
            ["lvl-3"] = 20.0
        };

        // Inverted wall top level & negative height -> unconnected positive fallback height
        var invertedWall = LevelConstraintPlanner.PlanWallSafe(levels, "lvl-2", "lvl-1", -500, 0.004, "w-inv");
        Assert.False(invertedWall.UseTopConstraint);
        Assert.Null(invertedWall.TopLevelId);
        Assert.True(invertedWall.UnconnectedHeightFeet > 9.0);
        Assert.NotNull(invertedWall.Warning);

        // Inverted column top level -> clamped to next strictly higher level (lvl-3)
        var invertedCol = LevelConstraintPlanner.PlanColumnSafe(levels, "lvl-2", "lvl-1", 0, 0.004, "c-inv");
        Assert.True(invertedCol.HasTopConstraint);
        Assert.Equal("lvl-3", invertedCol.TopLevelId);
        Assert.NotNull(invertedCol.Warning);

        // Single-story column with no higher level -> omits top level binding safely
        var singleLevel = new Dictionary<string, double>(StringComparer.Ordinal) { ["lvl-1"] = 0.0 };
        var singleCol = LevelConstraintPlanner.PlanColumnSafe(singleLevel, "lvl-1", "lvl-1", 3000, 0.004, "c-single");
        Assert.False(singleCol.HasTopConstraint);
        Assert.Null(singleCol.TopLevelId);
        Assert.NotNull(singleCol.Warning);
    }

    [Fact]
    public void OpeningValidationRejectsCurtainWallHostAndUnhostedFamilies()
    {
        var curtainResult = RevitGeometrySanitizer.ValidateOpeningHost(
            "Doors", "d-1", "w-curtain", hostExists: true, isHostValid: true, isCurtainWall: true, hasBoundedCurve: true);
        Assert.False(curtainResult.IsValid);
        Assert.Contains("Curtain Wall", curtainResult.Warning);

        var missingResult = RevitGeometrySanitizer.ValidateOpeningHost(
            "Windows", "win-1", "w-missing", hostExists: false, isHostValid: false, isCurtainWall: false, hasBoundedCurve: false);
        Assert.False(missingResult.IsValid);

        var unhostedOnly = new[]
        {
            new FamilySymbolSnapshot(1, "Generic", "Unhosted Door", 3.0, 7.0, IsPrimaryCategory: true, IsHosted: false)
        };
        var skipped = ElementTypeResolver.ResolveFamilySymbol(
            RevitElementCategoryKind.Door, "Unhosted Door", 900, 2100, unhostedOnly, "d-2");
        Assert.Equal(TypeResolutionKind.SkippedNoCategory, skipped.Kind);
        Assert.Contains("OneLevelBasedHosted", skipped.Warning);

        var mixedSymbols = new[]
        {
            new FamilySymbolSnapshot(1, "Generic", "SharedDoor", 3.0, 7.0, IsPrimaryCategory: true, IsHosted: false),
            new FamilySymbolSnapshot(2, "HostedFamily", "SharedDoor", 3.0, 7.0, IsPrimaryCategory: true, IsHosted: true)
        };
        var preferred = ElementTypeResolver.ResolveFamilySymbol(
            RevitElementCategoryKind.Door, "SharedDoor", 900, 2100, mixedSymbols, "d-3");
        Assert.Equal(2L, preferred.MatchedSymbol?.ElementId);
    }

    [Fact]
    public void ResolveWallTypeClampsSubMinimumThicknessToTenMillimetres()
    {
        var wallTypes = new[]
        {
            new WallTypeSnapshot(1, "Basic Wall", "Generic - 200mm", ElementTypeResolver.MillimetresToFeet(200), IsBasic: true)
        };
        var used = new HashSet<string>(["Generic - 200mm"], StringComparer.OrdinalIgnoreCase);

        var resolved = ElementTypeResolver.ResolveWallType(null, null, 2.0, wallTypes, used, "w-thin");
        Assert.Equal(TypeResolutionKind.DuplicateRequested, resolved.Kind);
        Assert.True(resolved.TargetWidthFeet >= ElementTypeResolver.MinWallWidthFeet);
        Assert.Contains("10mm", resolved.DuplicatedTypeName);
    }

    [Fact]
    public void ExecuteIsolatedPassSkipsBadElementAndPreservesAllValidElements()
    {
        var warnings = new List<string>();
        var walls = new[]
        {
            new WallElement("w-1", "lvl-1", new(0, 0), new(5000, 0), 200, 3000),
            new WallElement("w-bad", "lvl-1", new(0, 0), new(1000, 0), 200, 3000),
            new WallElement("w-3", "lvl-1", new(0, 4000), new(5000, 4000), 200, 3000)
        };

        var succeeded = new List<string>();
        var count = BuildWarningAggregator.ExecuteIsolatedPass(
            ModelBuildPass.Walls,
            walls,
            w =>
            {
                if (w.Id == "w-bad")
                {
                    throw new InvalidOperationException("Simulated Revit API failure.");
                }

                succeeded.Add(w.Id);
                return true;
            },
            warnings,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, count);
        Assert.Equal(["w-1", "w-3"], succeeded);
        var warning = Assert.Single(warnings);
        Assert.Equal("[Walls] Skipped w-bad: Simulated Revit API failure.", warning);
    }

    [Fact]
    public void WarningAggregatorSummarizesMoreThanFiveRepetitiveSkipWarnings()
    {
        var raw = Enumerable.Range(1, 8)
            .Select(i => $"[Walls] Skipped wall-{i:000}: Short curve (0.0010 ft <= 0.0040 ft tolerance).")
            .Append("[Floors] Skipped floor-1: Degenerate polygon.")
            .ToArray();

        var aggregated = BuildWarningAggregator.Aggregate(raw);

        Assert.Equal(2, aggregated.Count);
        Assert.Contains("8 total", aggregated[0]);
        Assert.Contains("wall-001", aggregated[0]);
        Assert.Contains("+3 more", aggregated[0]);
        Assert.Equal("[Floors] Skipped floor-1: Degenerate polygon.", aggregated[1]);
    }

    [Fact]
    public void ModelBuildPlanAcceptsZeroHeightForRuntimeSafeClampingWhileRejectingMissingRefs()
    {
        var model = new SemanticBuildingModel
        {
            Levels = [new("lvl-1", "Ground", 0), new("lvl-2", "Upper", 3500)],
            Walls = [new("w-1", "lvl-2", new(0, 0), new(3000, 0), 200, 0) { TopLevelId = "lvl-1" }]
        };

        var plan = ModelBuildPlan.Create(model);
        Assert.Equal(Enum.GetValues<ModelBuildPass>().Length, plan.Count);

        var sink = new InMemoryFailureCaptureSink();
        var processor = new RevitFailureProcessor(new ExecutionHostOptions(), sink, NullLogger<RevitFailureProcessor>.Instance);
        var ops = new FakeFailureOps(
            new FailureMessageDescriptor(Guid.NewGuid(), RevitFailureSeverity.Warning, "Minor overlap", [1], false),
            new FailureMessageDescriptor(Guid.NewGuid(), RevitFailureSeverity.Error, "Join cut error", [2], true, "Unjoin Elements"));
        var outcome = processor.ProcessFailures(ops);
        Assert.Equal(RevitFailureOutcome.ProceedWithCommit, outcome);
        Assert.Contains(sink.GetRecords(), r => r.Disposition == FailureDisposition.ResolvedError);
        Assert.DoesNotContain(sink.GetRecords(), r => r.Disposition == FailureDisposition.RolledBack);
    }

    [Fact]
    public async Task RepeatedIdenticalErrorsAggregateIntoSingleTotalEntry()
    {
        var repeated = Enumerable.Repeat("Can't keep elements joined.", 537)
            .Append("Distinct error")
            .ToArray();

        var aggregated = BuildWarningAggregator.AggregateErrors(repeated);
        Assert.Equal(2, aggregated.Count);
        Assert.Equal("Can't keep elements joined (537 total).", aggregated[0]);
        Assert.Equal("Distinct error", aggregated[1]);

        var model = new SemanticBuildingModel();
        var builder = new Reviteer.RevitBridge.Features.ModelBuilder.ModelBuilder(
            new InlineDispatcher(),
            new RepeatedErrorAdapter());
        var response = await builder.BuildAsync(
            new BuildRevitModelRequest(model, null, Path.GetFullPath("out.rvt")),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(response.Succeeded);
        var singleError = Assert.Single(response.Errors);
        Assert.Equal("Can't keep elements joined (537 total).", singleError);
    }

    private sealed class RepeatedErrorAdapter : IRevitModelBuildAdapter
    {
        public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request)
            => new RepeatedErrorDoc();
    }

    private sealed class RepeatedErrorDoc : IModelBuildDocument
    {
        public RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> elementIds, CancellationToken cancellationToken)
            => new(pass.Pass.ToString(), 0, 0, [], pass.Pass == ModelBuildPass.Walls ? Enumerable.Repeat("Can't keep elements joined.", 537).ToArray() : []);

        public void Save(string outputPath) { }
        public void Dispose() { }
    }

    private sealed class InlineDispatcher : IRevitCommandDispatcher
    {
        public int PendingCount => 0;
        public long TotalExecutedCount => 0;
        public long TotalFailedCount => 0;
        public int ExecutePending(IRevitExecutionContext context) => 0;
        public Task<T> EnqueueAsync<T>(string commandName, Func<IRevitExecutionContext, T> execute, CancellationToken cancellationToken = default)
            => Task.FromResult(execute(new RevitExecutionContext(null, new InMemoryFailureCaptureSink(), new InMemoryDialogCaptureSink(), cancellationToken)));
        public Task EnqueueAsync(string name, Action<IRevitExecutionContext> execute, CancellationToken cancellationToken = default)
            => EnqueueAsync(name, context => { execute(context); return true; }, cancellationToken);
    }

    private sealed class FakeFailureOps(params FailureMessageDescriptor[] messages) : IFailureOperations
    {
        public IReadOnlyList<FailureMessageDescriptor> GetFailureMessages() => messages;
        public void DeleteWarning(FailureMessageDescriptor failure) { }
        public void ResolveFailure(FailureMessageDescriptor failure) { }
    }
}
