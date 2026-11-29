#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Microsoft.Extensions.Logging;

namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Revit <see cref="IExternalEventHandler"/> adapter that drains queued commands
/// inside Revit's single-threaded UI loop.
/// </summary>
public sealed class RevitExternalEventAdapter : IExternalEventHandler
{
    private readonly IRevitCommandDispatcher _dispatcher;
    private readonly IFailureCaptureSink _failureSink;
    private readonly IDialogCaptureSink _dialogSink;

    public RevitExternalEventAdapter(
        IRevitCommandDispatcher dispatcher,
        IFailureCaptureSink failureSink,
        IDialogCaptureSink dialogSink)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(failureSink);
        ArgumentNullException.ThrowIfNull(dialogSink);

        _dispatcher = dispatcher;
        _failureSink = failureSink;
        _dialogSink = dialogSink;
    }

    /// <inheritdoc />
    public void Execute(UIApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var context = new RevitExecutionContext(
            nativeUiApplication: app,
            failures: _failureSink,
            dialogs: _dialogSink,
            cancellationToken: CancellationToken.None);

        _dispatcher.ExecutePending(context);
    }

    /// <inheritdoc />
    public string GetName() => "Reviteer Execution Host";
}

/// <summary>
/// Revit <see cref="IFailuresPreprocessor"/> adapter delegating deterministic warning suppression,
/// bounded error resolution, and fatal rollback decisions to <see cref="RevitFailureProcessor"/>.
/// </summary>
public sealed class RevitFailuresPreprocessor : IFailuresPreprocessor
{
    private readonly RevitFailureProcessor _processor;

    public RevitFailuresPreprocessor(RevitFailureProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        _processor = processor;
    }

    /// <summary>
    /// Attaches this preprocessor to a Revit transaction's <see cref="FailureHandlingOptions"/>
    /// with deterministic rollback cleanup and delayed mini-warning suppression.
    /// </summary>
    public void ConfigureFailureHandling(FailureHandlingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.SetFailuresPreprocessor(this);
        options.SetClearAfterRollback(true);
        options.SetDelayedMiniWarnings(false);
    }

    /// <inheritdoc />
    public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
    {
        ArgumentNullException.ThrowIfNull(failuresAccessor);

        var adapter = new RevitFailuresAccessorAdapter(failuresAccessor);
        var outcome = _processor.ProcessFailures(adapter);

        return outcome switch
        {
            RevitFailureOutcome.ProceedWithCommit => FailureProcessingResult.ProceedWithCommit,
            RevitFailureOutcome.ProceedWithRollBack => FailureProcessingResult.ProceedWithRollBack,
            _ => FailureProcessingResult.Continue
        };
    }

    private sealed class RevitFailuresAccessorAdapter : IFailureOperations
    {
        private readonly FailuresAccessor _accessor;
        private readonly Dictionary<FailureMessageDescriptor, FailureMessageAccessor> _nativeByDescriptor =
            new(ReferenceEqualityComparer.Instance);

        public RevitFailuresAccessorAdapter(FailuresAccessor accessor)
        {
            _accessor = accessor;
        }

        public IReadOnlyList<FailureMessageDescriptor> GetFailureMessages()
        {
            _nativeByDescriptor.Clear();

            var nativeMessages = _accessor.GetFailureMessages();
            var descriptors = new List<FailureMessageDescriptor>(nativeMessages.Count);

            foreach (var native in nativeMessages)
            {
                var hasResolutions = native.HasResolutions();
                var elementIds = native.GetFailingElementIds()
                    .Select(id => id.Value)
                    .ToArray();

                var descriptor = new FailureMessageDescriptor(
                    DefinitionId: native.GetFailureDefinitionId()?.Guid ?? Guid.Empty,
                    Severity: MapSeverity(native.GetSeverity()),
                    Description: native.GetDescriptionText() ?? string.Empty,
                    FailingElementIds: elementIds,
                    HasResolutions: hasResolutions,
                    DefaultResolutionCaption: hasResolutions ? native.GetDefaultResolutionCaption() : null);

                _nativeByDescriptor[descriptor] = native;
                descriptors.Add(descriptor);
            }

            return descriptors;
        }

        public void DeleteWarning(FailureMessageDescriptor failure)
        {
            if (_nativeByDescriptor.TryGetValue(failure, out var native))
            {
                _accessor.DeleteWarning(native);
            }
        }

        public void ResolveFailure(FailureMessageDescriptor failure)
        {
            if (_nativeByDescriptor.TryGetValue(failure, out var native))
            {
                _accessor.ResolveFailure(native);
            }
        }

        private static RevitFailureSeverity MapSeverity(FailureSeverity severity)
            => severity switch
            {
                FailureSeverity.Warning => RevitFailureSeverity.Warning,
                FailureSeverity.Error => RevitFailureSeverity.Error,
                FailureSeverity.DocumentCorruption => RevitFailureSeverity.DocumentCorruption,
                _ => RevitFailureSeverity.None
            };
    }
}

/// <summary>
/// Attaches <see cref="RevitDialogSuppressionPolicy"/> to Revit's <c>DialogBoxShowing</c> event
/// so unattended runs never stall on modal dialogs.
/// </summary>
public sealed class RevitDialogSuppressor : IDisposable
{
    private readonly RevitDialogSuppressionPolicy _policy;
    private UIControlledApplication? _controlledApp;
    private UIApplication? _uiApp;

    public RevitDialogSuppressor(RevitDialogSuppressionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _policy = policy;
    }

    /// <summary>
    /// Subscribes to <c>UIControlledApplication.DialogBoxShowing</c>.
    /// </summary>
    public void Attach(UIControlledApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        Detach();
        _controlledApp = application;
        _controlledApp.DialogBoxShowing += OnDialogBoxShowing;
    }

    /// <summary>
    /// Subscribes to <c>UIApplication.DialogBoxShowing</c>.
    /// </summary>
    public void Attach(UIApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        Detach();
        _uiApp = application;
        _uiApp.DialogBoxShowing += OnDialogBoxShowing;
    }

    /// <summary>
    /// Detaches any active <c>DialogBoxShowing</c> subscription.
    /// </summary>
    public void Detach()
    {
        if (_controlledApp is not null)
        {
            _controlledApp.DialogBoxShowing -= OnDialogBoxShowing;
            _controlledApp = null;
        }

        if (_uiApp is not null)
        {
            _uiApp.DialogBoxShowing -= OnDialogBoxShowing;
            _uiApp = null;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Detach();

    private void OnDialogBoxShowing(object? sender, DialogBoxShowingEventArgs args)
    {
        var taskDialogArgs = args as TaskDialogShowingEventArgs;
        var decision = _policy.Evaluate(
            dialogId: args.DialogId,
            message: taskDialogArgs?.Message,
            isTaskDialog: taskDialogArgs is not null);

        if (decision.ShouldSuppress)
        {
            args.OverrideResult(decision.OverrideResult);
        }
    }
}

/// <summary>
/// Manages the live Revit <see cref="ExternalEvent"/> binding and dialog suppressor lifetime
/// for an active Revit session.
/// </summary>
public sealed partial class RevitExecutionHostSession : IDisposable
{
    private readonly DeferredExternalEventSignal _signal;
    private readonly RevitExternalEventAdapter _eventAdapter;
    private readonly RevitDialogSuppressor _dialogSuppressor;
    private readonly ILogger<RevitExecutionHostSession> _logger;

    private ExternalEvent? _externalEvent;

    public RevitExecutionHostSession(
        DeferredExternalEventSignal signal,
        RevitExternalEventAdapter eventAdapter,
        RevitDialogSuppressor dialogSuppressor,
        ILogger<RevitExecutionHostSession> logger)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(eventAdapter);
        ArgumentNullException.ThrowIfNull(dialogSuppressor);
        ArgumentNullException.ThrowIfNull(logger);

        _signal = signal;
        _eventAdapter = eventAdapter;
        _dialogSuppressor = dialogSuppressor;
        _logger = logger;
    }

    /// <summary>
    /// Initializes the Revit <see cref="ExternalEvent"/> and attaches dialog suppression during <c>OnStartup</c>.
    /// Must be invoked on Revit's UI thread within a valid Revit API context.
    /// </summary>
    public void Initialize(UIControlledApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);

        _externalEvent ??= ExternalEvent.Create(_eventAdapter);
        _signal.Bind(() => MapDispatchStatus(_externalEvent.Raise()));
        _dialogSuppressor.Attach(application);
        LogHostInitialized(_logger);
    }

    /// <summary>
    /// Initializes the Revit <see cref="ExternalEvent"/> and attaches dialog suppression for an active <see cref="UIApplication"/>.
    /// Must be invoked on Revit's UI thread within a valid Revit API context.
    /// </summary>
    public void Initialize(UIApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);

        _externalEvent ??= ExternalEvent.Create(_eventAdapter);
        _signal.Bind(() => MapDispatchStatus(_externalEvent.Raise()));
        _dialogSuppressor.Attach(application);
        LogHostInitialized(_logger);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _signal.Unbind();
        _dialogSuppressor.Dispose();
        _externalEvent?.Dispose();
        _externalEvent = null;
    }

    private static ExternalEventDispatchStatus MapDispatchStatus(ExternalEventRequest request)
        => request switch
        {
            ExternalEventRequest.Accepted => ExternalEventDispatchStatus.Accepted,
            ExternalEventRequest.Pending => ExternalEventDispatchStatus.Pending,
            ExternalEventRequest.Denied => ExternalEventDispatchStatus.Denied,
            ExternalEventRequest.TimedOut => ExternalEventDispatchStatus.TimedOut,
            _ => ExternalEventDispatchStatus.Denied
        };

    [LoggerMessage(Level = LogLevel.Information, Message = "Revit ExecutionHost ExternalEvent and dialog suppressor initialized.")]
    private static partial void LogHostInitialized(ILogger logger);
}
#endif
