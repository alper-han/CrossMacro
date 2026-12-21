namespace CrossMacro.UI.ViewModels.Automation;

/// <summary>UI editing buffer for a persisted Core shortcut task.</summary>
public sealed partial class ShortcutTaskEditor() : TaskEditorBase<ShortcutTask>("New Shortcut")
{
    [ObservableProperty] private string macroFilePath = string.Empty;
    [ObservableProperty] private string releaseMacroFilePath = string.Empty;
    [ObservableProperty] private bool runOnRelease;
    [ObservableProperty] private bool runOnPress = true;
    [ObservableProperty] private ObservableCollection<string> hotkeys = [];
    [ObservableProperty] private double playbackSpeed = PlaybackOptions.DefaultSpeedMultiplier;
    [ObservableProperty] private bool isEnabled;
    [ObservableProperty] private bool loopEnabled;
    [ObservableProperty] private int repeatCount;
    [ObservableProperty] private int repeatDelayMs;
    [ObservableProperty] private bool useRandomRepeatDelay;
    [ObservableProperty] private int repeatDelayMinMs;
    [ObservableProperty] private int repeatDelayMaxMs;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsToggleLoop))] private bool runWhileHeld;
    [ObservableProperty] private ObservableCollection<ShortcutWindowRuleEditor> windowRules = [];
    [ObservableProperty] private DateTime? lastTriggeredTime;
    [ObservableProperty] private string? lastStatus;

    public bool CanBeEnabled => (!RunOnPress || !string.IsNullOrWhiteSpace(MacroFilePath))
        && (!RunOnRelease || !string.IsNullOrWhiteSpace(ReleaseMacroFilePath))
        && Hotkeys.Any(static hotkey => !string.IsNullOrWhiteSpace(hotkey))
        && WindowRules.All(rule => rule.IsValid);

    public bool IsToggleLoop
    {
        get => !RunWhileHeld;
        set
        {
            if (value) { RunWhileHeld = false; }
        }
    }

    protected override void LoadCore(ShortcutTask source)
    {
        Id = source.Id;
        Name = source.Name;
        // A single action uses the primary path on disk, regardless of its edge.
        RunOnPress = !source.RunOnRelease;
        RunOnRelease = source.UsesReleaseTrigger;
        MacroFilePath = RunOnPress ? source.MacroFilePath : string.Empty;
        ReleaseMacroFilePath = source.RunOnRelease ? source.MacroFilePath : source.ReleaseMacroFilePath;
        ReplaceHotkeys(source.Hotkeys);
        PlaybackSpeed = source.PlaybackSpeed;
        IsEnabled = false;
        LoopEnabled = source.IsLoopEnabled;
        RepeatCount = source.RepeatCount;
        RepeatDelayMs = source.RepeatDelayMs;
        UseRandomRepeatDelay = source.UseRandomRepeatDelay;
        RepeatDelayMinMs = source.RepeatDelayMinMs;
        RepeatDelayMaxMs = source.RepeatDelayMaxMs;
        RunWhileHeld = LoopEnabled && source.RunWhileHeld;
        ReplaceWindowRules(source.WindowRules);
        IsEnabled = source.IsEnabled;
        LastTriggeredTime = source.LastTriggeredTime;
        LastStatus = source.LastStatus;
    }

    public override ShortcutTask ToCore()
    {
        var target = new ShortcutTask
        {
            Id = Id,
            Name = Name,
            MacroFilePath = RunOnPress ? MacroFilePath : ReleaseMacroFilePath,
            ReleaseMacroFilePath = RunOnPress && RunOnRelease ? ReleaseMacroFilePath : string.Empty,
            RunOnRelease = !RunOnPress,
            RunOnPressAndRelease = RunOnPress && RunOnRelease,
        };
        foreach (var hotkey in Hotkeys)
        {
            target.Hotkeys.Add(hotkey);
        }
        target.PlaybackSpeed = PlaybackSpeed;
        target.IsEnabled = IsEnabled;
        target.LoopEnabled = LoopEnabled && !RunWhileHeld;
        target.RepeatCount = RepeatCount;
        target.RepeatDelayMs = RepeatDelayMs;
        target.UseRandomRepeatDelay = UseRandomRepeatDelay;
        target.RepeatDelayMinMs = RepeatDelayMinMs;
        target.RepeatDelayMaxMs = RepeatDelayMaxMs;
        target.RunWhileHeld = LoopEnabled && RunWhileHeld;
        foreach (var rule in WindowRules)
        {
            target.WindowRules.Add(rule.ToCore());
        }
        target.LastTriggeredTime = LastTriggeredTime;
        target.LastStatus = LastStatus;
        target.Normalize();
        return target;
    }

    public void SyncRuntimeStatus(DateTime? timestamp, string? status)
    {
        ApplyPersistedState(() =>
        {
            LastTriggeredTime = timestamp;
            LastStatus = status;
        });
    }

    protected override bool IsConfigurationProperty(string? propertyName) =>
        propertyName is not (nameof(CanBeEnabled) or nameof(IsToggleLoop)
            or nameof(LastTriggeredTime) or nameof(LastStatus));

    public bool AddHotkey(string hotkey)
    {
        ArgumentNullException.ThrowIfNull(hotkey);
        var normalized = hotkey.Trim();
        if (normalized.Length is 0 || Hotkeys.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        Hotkeys.Add(normalized);
        MarkEdited();
        NotifyCanBeEnabledChanged();
        return true;
    }

    public bool RemoveHotkey(string hotkey)
    {
        var existing = Hotkeys.FirstOrDefault(candidate => string.Equals(candidate, hotkey, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return false;
        }

        _ = Hotkeys.Remove(existing);
        MarkEdited();
        NotifyCanBeEnabledChanged();
        return true;
    }

    public void AddWindowRule()
    {
        var rule = new ShortcutWindowRuleEditor();
        rule.PropertyChanged += OnWindowRulePropertyChanged;
        WindowRules.Add(rule);
        MarkEdited();
        if (IsEnabled)
        {
            IsEnabled = false;
        }
        NotifyCanBeEnabledChanged();
    }

    public void RemoveWindowRule(ShortcutWindowRuleEditor rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        rule.PropertyChanged -= OnWindowRulePropertyChanged;
        _ = WindowRules.Remove(rule);
        MarkEdited();
        NotifyCanBeEnabledChanged();
    }

    partial void OnMacroFilePathChanged(string value) => NotifyCanBeEnabledChanged();
    partial void OnReleaseMacroFilePathChanged(string value) => NotifyCanBeEnabledChanged();

    // Unchecking the only selected edge switches to the other one. Never replace
    // a file the user already picked for that edge.
    partial void OnRunOnPressChanged(bool value)
    {
        if (!value && !RunOnRelease)
        {
            if (string.IsNullOrEmpty(ReleaseMacroFilePath))
            {
                ReleaseMacroFilePath = MacroFilePath;
                MacroFilePath = string.Empty;
            }
            RunOnRelease = true;
        }
        NotifyCanBeEnabledChanged();
    }

    partial void OnRunOnReleaseChanged(bool value)
    {
        if (value)
        {
            LoopEnabled = false;
        }
        else if (!RunOnPress)
        {
            if (string.IsNullOrEmpty(MacroFilePath))
            {
                MacroFilePath = ReleaseMacroFilePath;
                ReleaseMacroFilePath = string.Empty;
            }
            RunOnPress = true;
        }
        NotifyCanBeEnabledChanged();
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (value && !CanBeEnabled) IsEnabled = false;
    }
    partial void OnPlaybackSpeedChanged(double value)
    {
        var normalized = PlaybackOptions.NormalizeSpeedMultiplier(value);
        if (Math.Abs(value - normalized) > double.Epsilon) PlaybackSpeed = normalized;
    }
    partial void OnRepeatDelayMsChanged(int value)
    {
        var normalized = PlaybackOptions.NormalizeDelayMs(value);
        if (value != normalized) RepeatDelayMs = normalized;
    }
    partial void OnLoopEnabledChanged(bool value)
    {
        if (!value) { RunWhileHeld = false; }
    }
    partial void OnRepeatDelayMinMsChanged(int value) => NormalizeDelayRange();
    partial void OnRepeatDelayMaxMsChanged(int value) => NormalizeDelayRange();

    private void NotifyCanBeEnabledChanged()
    {
        OnPropertyChanged(nameof(CanBeEnabled));
        if (IsEnabled && !CanBeEnabled) { IsEnabled = false; }
    }

    private void ReplaceHotkeys(IEnumerable<string> hotkeys)
    {
        Hotkeys.Clear();
        foreach (var hotkey in hotkeys)
        {
            _ = AddHotkey(hotkey);
        }
    }

    private void ReplaceWindowRules(IEnumerable<ShortcutWindowRule> rules)
    {
        foreach (var existingRule in WindowRules)
        {
            existingRule.PropertyChanged -= OnWindowRulePropertyChanged;
        }

        WindowRules.Clear();
        foreach (var sourceRule in rules.Where(rule => rule is not null))
        {
            var rule = new ShortcutWindowRuleEditor();
            rule.Load(sourceRule);
            rule.PropertyChanged += OnWindowRulePropertyChanged;
            WindowRules.Add(rule);
        }
    }

    private void OnWindowRulePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShortcutWindowRuleEditor.Field)
            or nameof(ShortcutWindowRuleEditor.MatchMode)
            or nameof(ShortcutWindowRuleEditor.Value)
            or nameof(ShortcutWindowRuleEditor.IsValid))
        {
            MarkEdited();
            if (IsEnabled && WindowRules.Any(rule => !rule.IsValid))
            {
                IsEnabled = false;
            }
            NotifyCanBeEnabledChanged();
        }
    }

    private void NormalizeDelayRange()
    {
        var (min, max) = PlaybackOptions.NormalizeDelayRange(RepeatDelayMinMs, RepeatDelayMaxMs);
        if (RepeatDelayMinMs != min)
        {
            RepeatDelayMinMs = min;
        }

        if (RepeatDelayMaxMs != max)
        {
            RepeatDelayMaxMs = max;
        }
    }
}
