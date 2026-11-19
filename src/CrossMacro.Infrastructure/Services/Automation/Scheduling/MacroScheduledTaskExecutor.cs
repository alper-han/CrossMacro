
namespace CrossMacro.Infrastructure.Services.Automation.Scheduling;

public sealed class MacroScheduledTaskExecutor(
    IMacroFileManager fileManager,
    Func<IMacroPlayer> playerFactory,
    TimeProvider timeProvider) : IScheduledTaskExecutor
{
    private readonly IMacroFileManager _fileManager = fileManager ?? throw new ArgumentNullException(nameof(fileManager));
    private readonly Func<IMacroPlayer> _playerFactory = playerFactory ?? throw new ArgumentNullException(nameof(playerFactory));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly AutomationUiContext _uiContext = new();

    public event EventHandler<TaskExecutedEventArgs>? TaskExecuted;
    public event EventHandler<ScheduledTaskStartingEventArgs>? TaskStarting;

    public async Task ExecuteAsync(ScheduledTask task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(task.MacroFilePath) || !File.Exists(task.MacroFilePath))
            {
                await SafeUpdateAsync(() =>
                {
                    task.LastStatus = "Macro file not found";
                    task.LastRunTime = _timeProvider.GetUtcNow().UtcDateTime;
                    UpdateScheduleAfterAttempt(task);
                }).ConfigureAwait(false);

                RaiseTaskExecuted(new TaskExecutedEventArgs(task, success: false, "Macro file not found"));
                return;
            }

            var macro = await _fileManager.LoadAsync(task.MacroFilePath).ConfigureAwait(false);
            if (macro is null)
            {
                await SafeUpdateAsync(() =>
                {
                    task.LastStatus = "Failed to load macro";
                    task.LastRunTime = _timeProvider.GetUtcNow().UtcDateTime;
                    UpdateScheduleAfterAttempt(task);
                }).ConfigureAwait(false);
                RaiseTaskExecuted(new TaskExecutedEventArgs(task, success: false, "Failed to load macro"));
                return;
            }

            // Update status immediately before execution starts
            await SafeUpdateAsync(() =>
            {
                task.LastStatus = "Running...";
                task.LastRunTime = _timeProvider.GetUtcNow().UtcDateTime;
            }).ConfigureAwait(false);
            RaiseTaskStarting(task);

            // Create new player instance for this execution to avoid conflicts
            using var player = _playerFactory();

            // Apply task-specific playback speed
            var options = new PlaybackOptions
            {
                SpeedMultiplier = PlaybackOptions.NormalizeSpeedMultiplier(task.PlaybackSpeed),
            };

            await player.PlayAsync(macro, options, cancellationToken).ConfigureAwait(false);

            // Update status after successful completion
            await SafeUpdateAsync(() =>
            {
                task.LastRunTime = _timeProvider.GetUtcNow().UtcDateTime;
                task.LastStatus = "Success";
                UpdateScheduleAfterAttempt(task);
            }).ConfigureAwait(false);

            RaiseTaskExecuted(new TaskExecutedEventArgs(task, success: true, "Executed successfully"));
        }
        catch (PlaybackAlreadyInProgressException)
        {
            // Playback already in progress - reschedule for next interval
            await SafeUpdateAsync(() =>
            {
                task.LastStatus = "Skipped (playback busy)";
                UpdateScheduleAfterAttempt(task);
            }).ConfigureAwait(false);
            RaiseTaskExecuted(new TaskExecutedEventArgs(task, success: false, "Playback was busy, will retry"));
        }
        catch (OperationCanceledException)
        {
            await SafeUpdateAsync(() =>
            {
                task.LastStatus = "Cancelled";
                task.LastRunTime = _timeProvider.GetUtcNow().UtcDateTime;
                UpdateScheduleAfterAttempt(task);
            }).ConfigureAwait(false);
            RaiseTaskExecuted(new TaskExecutedEventArgs(task, success: false, "Cancelled"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var message = ex is ScriptEffectDeniedException ? "Script step denied by policy." : ex.Message;
            await SafeUpdateAsync(() =>
            {
                task.LastStatus = $"Error: {message}";
                task.LastRunTime = _timeProvider.GetUtcNow().UtcDateTime;
                UpdateScheduleAfterAttempt(task);
            }).ConfigureAwait(false);
            RaiseTaskExecuted(new TaskExecutedEventArgs(task, success: false, message));
            if (ex is ScriptEffectDeniedException)
            {
                throw;
            }
        }
    }

    private void UpdateScheduleAfterAttempt(ScheduledTask task)
    {
        if (task.Type is ScheduleType.Interval or ScheduleType.Weekly)
        {
            task.CalculateNextRunTime(_timeProvider.GetUtcNow().UtcDateTime);
            return;
        }

        if (task.Type is ScheduleType.SpecificTime)
        {
            task.IsEnabled = false;
            task.NextRunTime = null;
        }
    }

    private Task SafeUpdateAsync(Action action) => _uiContext.InvokeAsync(action);

    private void RaiseTaskStarting(ScheduledTask task)
    {
        TaskStarting.RaiseSafely(this, new ScheduledTaskStartingEventArgs(task), nameof(MacroScheduledTaskExecutor));
    }

    private void RaiseTaskExecuted(TaskExecutedEventArgs args)
    {
        TaskExecuted.RaiseSafely(this, args, nameof(MacroScheduledTaskExecutor));
    }
}
