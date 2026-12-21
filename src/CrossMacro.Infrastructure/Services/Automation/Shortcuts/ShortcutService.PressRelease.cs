namespace CrossMacro.Infrastructure.Services.Automation.Shortcuts;

public sealed partial class ShortcutService
{
    private readonly HashSet<int> _pressedReleaseKeys = [];
    private readonly Dictionary<Guid, PressReleaseSession> _pressReleaseTails = new();
    private readonly HashSet<PressReleaseSession> _pressReleaseSessions = [];

    private IReadOnlyList<PressReleaseSession> RegisterPressReleaseSessions(
        IReadOnlyList<ShortcutCandidate> candidates, RawHotkeyInputEventArgs input)
    {
        List<PressReleaseSession>? sessions = null;
        lock (_lock)
        {
            if (_disposed || !IsListening || _pressedReleaseKeys.Contains(input.KeyCode))
            {
                return [];
            }

            for (var index = 0; index < candidates.Count; index++)
            {
                var task = candidates[index].Task;
                if (!Tasks.Contains(task) || !task.IsEnabled || !task.UsesReleaseTrigger)
                {
                    continue;
                }

                var session = CreatePressReleaseSession(task, CancellationToken.None);
                session.Keys.UnionWith(input.PressedModifiers);
                _ = session.Keys.Add(input.KeyCode);
                _ = _pressedReleaseKeys.Add(input.KeyCode);
                (sessions ??= []).Add(session);
            }
        }
        return sessions ?? (IReadOnlyList<PressReleaseSession>)[];
    }

    // Pairs queue on press. Release-only aliases queue on key-up, so holding one
    // alias cannot delay a different alias that was released first.
    private PressReleaseSession CreatePressReleaseSession(ShortcutTask task, CancellationToken cancellationToken)
    {
        var session = new PressReleaseSession(task, cancellationToken);
        if (session.PressPath is not null)
        {
            EnqueueSession(session);
        }
        _ = _pressReleaseSessions.Add(session);
        return session;
    }

    // Both the physical event and manual execution reserve their place under _lock,
    // before asynchronous window matching or playback can reorder the actions.
    private void EnqueueSession(PressReleaseSession session)
    {
        if (_pressReleaseTails.TryGetValue(session.Task.Id, out var previous))
        {
            session.PreviousExecution = previous.Completion.Task;
        }
        _pressReleaseTails[session.Task.Id] = session;
    }

    private void SignalRelease(PressReleaseSession session)
    {
        if (session.PressPath is null)
        {
            EnqueueSession(session);
        }
        _ = session.Released.TrySetResult();
    }

    private Task? ResolvePressReleaseSessionsAsync(IReadOnlyList<PressReleaseSession> sessions, ShortcutTask? selected)
    {
        Task? execution = null;
        foreach (var session in sessions)
        {
            var accepted = ReferenceEquals(session.Task, selected);
            var pending = ExecutePressReleaseSessionAsync(session, accepted);
            if (accepted)
            {
                execution = pending;
            }
        }
        return execution;
    }

    private async Task ExecutePressReleaseSessionAsync(PressReleaseSession session, bool accepted, bool propagateDenial = false)
    {
        try
        {
            var token = session.Cancellation.Token;
            if (!accepted)
            {
                return;
            }

            if (session.PressPath is null)
            {
                await session.Released.Task.WaitAsync(token).ConfigureAwait(false);
            }
            await session.PreviousExecution.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_lock)
            {
                if (!Tasks.Contains(session.Task) || !session.Task.UsesReleaseTrigger)
                {
                    return;
                }
            }

            if (session.PressPath is { } pressPath)
            {
                if (!await ExecuteTaskAsync(session.Task, cancellationToken: token, macroFilePath: pressPath,
                    forceSingleShot: true, propagateDenial: propagateDenial).ConfigureAwait(false))
                {
                    return;
                }
                await session.Released.Task.WaitAsync(token).ConfigureAwait(false);
            }

            _ = await ExecuteTaskAsync(session.Task,
                cancellationToken: token, macroFilePath: session.ReleasePath, forceSingleShot: true, propagateDenial: propagateDenial).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested)
        {
            // Disabling, deleting, editing or changing profiles cancels the gesture.
        }
        finally
        {
            lock (_lock)
            {
                _ = _pressReleaseSessions.Remove(session);
            }
            _ = CompletePressReleaseSessionAsync(session);
            session.Cancellation.Dispose();
        }
    }

    private async Task CompletePressReleaseSessionAsync(PressReleaseSession session)
    {
        // Canceling this run must not let successors overtake its unfinished predecessor.
        await session.PreviousExecution.ConfigureAwait(false);
        lock (_lock)
        {
            if (_pressReleaseTails.TryGetValue(session.Task.Id, out var tail) && ReferenceEquals(tail, session))
            {
                _ = _pressReleaseTails.Remove(session.Task.Id);
            }
        }
        _ = session.Completion.TrySetResult();
    }

    private void ReleasePressReleaseSessions(int keyCode)
    {
        lock (_lock)
        {
            // Reconfiguration cancels actions, not the physical key-down. Auto-repeat
            // must not arm the new configuration until the main key has come up.
            _ = _pressedReleaseKeys.Remove(keyCode);
            foreach (var session in _pressReleaseSessions)
            {
                if (!session.Released.Task.IsCompleted && !session.Cancellation.IsCancellationRequested
                    && session.Keys.Contains(keyCode))
                {
                    SignalRelease(session);
                }
            }
        }
    }

    // Called under _lock. Do not synthesize release actions after configuration
    // changes or shutdown: pending gestures belong to the old configuration.
    private void CancelPressReleaseSessions(Guid? taskId = null)
    {
        // Cancellation can complete a session and remove it from the set.
        var sessions = _pressReleaseSessions.ToArray();
        for (var index = 0; index < sessions.Length; index++)
        {
            var session = sessions[index];
            if (taskId is null || session.Task.Id == taskId)
            {
                session.Cancellation.Cancel();
            }
        }
        if (taskId is { } id)
        {
            _ = _pressReleaseTails.Remove(id);
        }
        else
        {
            _pressReleaseTails.Clear();
        }
    }

    private sealed class PressReleaseSession(ShortcutTask task, CancellationToken cancellationToken)
    {
        public ShortcutTask Task { get; } = task;
        public string? PressPath { get; } = task.RunOnPressAndRelease ? task.MacroFilePath : null;
        public string ReleasePath { get; } = task.RunOnPressAndRelease ? task.ReleaseMacroFilePath : task.MacroFilePath;
        public Task PreviousExecution { get; set; } = System.Threading.Tasks.Task.CompletedTask;
        public HashSet<int> Keys { get; } = [];
        public CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
