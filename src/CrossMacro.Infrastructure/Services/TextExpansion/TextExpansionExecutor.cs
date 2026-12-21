
namespace CrossMacro.Infrastructure.Services.TextExpansion;

public sealed class TextExpansionExecutor : ITextExpansionExecutor, IAsyncDisposable
{
    private readonly Func<IInputSimulator> _inputSimulatorFactory;
    private readonly TextExpansionClipboardInserter _clipboardInserter;
    private readonly TextExpansionDirectTypingInserter _directTypingInserter;
    private readonly TimeProvider _timeProvider;
    private readonly IMacroFileManager? _macroFiles;
    private readonly Func<IMacroPlayer>? _playerFactory;
    private readonly Lock _simulatorLock = new();
    private readonly SemaphoreSlim _simulatorLease = new(1, 1);

    private IInputSimulator? _inputSimulator;
    private bool _isDisposed;

    public TextExpansionExecutor(
        IClipboardService clipboardService,
        IKeyboardLayoutService layoutService,
        Func<IInputSimulator> inputSimulatorFactory,
        TimeProvider? timeProvider = null,
        IMacroFileManager? macroFiles = null,
        Func<IMacroPlayer>? playerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(layoutService);
        ArgumentNullException.ThrowIfNull(inputSimulatorFactory);

        _inputSimulatorFactory = inputSimulatorFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _macroFiles = macroFiles;
        _playerFactory = playerFactory;
        _clipboardInserter = new TextExpansionClipboardInserter(clipboardService, _timeProvider);
        _directTypingInserter = new TextExpansionDirectTypingInserter(layoutService, _timeProvider);
    }

    public async Task ExpandAsync(TextExpansionEntry expansion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expansion);

        await _simulatorLease.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_simulatorLock)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
            }

            if (expansion.MacroFilePath is { } path)
            {
                await RunMacroAsync(path, expansion.Trigger.Length, cancellationToken).ConfigureAwait(false);
                return;
            }

            var inputSimulator = await GetOrCreateInputSimulatorAsync(cancellationToken).ConfigureAwait(false);
            var directTypingValidated = false;

            if (ShouldPreValidateDirectTyping(expansion))
            {
                _directTypingInserter.ValidateSupport(inputSimulator, expansion.Replacement);
                directTypingValidated = true;
            }

            if (expansion.InsertionMode is TextInsertionMode.DirectTyping)
            {
                await BackspaceTriggerAsync(inputSimulator, expansion.Trigger.Length, cancellationToken).ConfigureAwait(false);
                Log.Debug("Inserting expansion using direct typing mode");
                await _directTypingInserter.InsertAsync(
                    inputSimulator,
                    expansion.Replacement,
                    expansion.DirectTypingMethod,
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            var preparedPaste = await _clipboardInserter.TryPrepareAsync(expansion.Replacement).ConfigureAwait(false);
            if (preparedPaste is not null)
            {
                try
                {
                    await BackspaceTriggerAsync(inputSimulator, expansion.Trigger.Length, cancellationToken).ConfigureAwait(false);
                    await _clipboardInserter.CommitAsync(inputSimulator, preparedPaste, expansion.Method, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await _clipboardInserter.RestoreAsync(preparedPaste).ConfigureAwait(false);
                }

                return;
            }

            Log.Information("Clipboard paste-mode insertion failed; falling back to direct typing");

            if (!directTypingValidated)
            {
                _directTypingInserter.ValidateSupport(inputSimulator, expansion.Replacement);
            }

            await BackspaceTriggerAsync(inputSimulator, expansion.Trigger.Length, cancellationToken).ConfigureAwait(false);
            await _directTypingInserter.InsertAsync(
                inputSimulator,
                expansion.Replacement,
                expansion.DirectTypingMethod,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _simulatorLease.Release();
        }
    }

    private async Task RunMacroAsync(string path, int triggerLength, CancellationToken cancellationToken)
    {
        if (_macroFiles is null || _playerFactory is null)
        {
            throw new InvalidOperationException("Macro playback is unavailable.");
        }

        // Load before erasing the trigger so a missing or unreadable file leaves the user's input intact.
        var macro = await _macroFiles.LoadAsync(path).ConfigureAwait(false)
            ?? throw new InvalidDataException("Failed to load the text expansion macro.");
        cancellationToken.ThrowIfCancellationRequested();
        using var player = _playerFactory();
        var simulator = await GetOrCreateInputSimulatorAsync(cancellationToken).ConfigureAwait(false);
        await BackspaceTriggerAsync(simulator, triggerLength, cancellationToken).ConfigureAwait(false);
        await player.PlayAsync(macro, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (!TryMarkDisposed(out var inputSimulatorToDispose))
        {
            return;
        }

        await _simulatorLease.WaitAsync().ConfigureAwait(false);
        try
        {
            inputSimulatorToDispose?.Dispose();
        }
        finally
        {
            _ = _simulatorLease.Release();
        }
    }

    private bool TryMarkDisposed(out IInputSimulator? inputSimulator)
    {
        lock (_simulatorLock)
        {
            inputSimulator = _inputSimulator;
            if (_isDisposed)
            {
                return false;
            }

            _isDisposed = true;
            _inputSimulator = null;
            return true;
        }
    }

    private bool ShouldPreValidateDirectTyping(TextExpansionEntry expansion)
    {
        return expansion.InsertionMode is TextInsertionMode.DirectTyping || !_clipboardInserter.IsSupported;
    }

    private async Task<IInputSimulator> GetOrCreateInputSimulatorAsync(CancellationToken cancellationToken)
    {
        IInputSimulator simulator;
        lock (_simulatorLock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            if (_inputSimulator is not null)
            {
                return _inputSimulator;
            }

            simulator = _inputSimulatorFactory();
        }

        await simulator.InitializeAsync(0, 0, cancellationToken).ConfigureAwait(false);

        lock (_simulatorLock)
        {
            if (_isDisposed)
            {
                simulator.Dispose();
                throw new ObjectDisposedException(nameof(TextExpansionExecutor));
            }

            if (_inputSimulator is null)
            {
                _inputSimulator = simulator;
                return simulator;
            }

            simulator.Dispose();
            return _inputSimulator;
        }
    }

    private async Task BackspaceTriggerAsync(IInputSimulator inputSimulator, int triggerLength, CancellationToken cancellationToken)
    {
        Log.Debug("Backspacing {Length} chars", triggerLength);
        for (var i = 0; i < triggerLength; i++)
        {
            await TextExpansionKeyDispatcher.SendKeyAsync(inputSimulator, InputEventCode.KEY_BACKSPACE, cancellationToken: cancellationToken, timeProvider: _timeProvider).ConfigureAwait(false);
        }
        await Task.Delay(TextExpansionExecutionTimings.TriggerBackspaceSettleDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
    }
}
