
namespace CrossMacro.UI.ViewModels.Automation;

/// <summary>
/// ViewModel for the Text Expansion tab - handles creating and managing text expansions
/// </summary>
public partial class TextExpansionViewModel : AutomationTabViewModelBase
{
    private readonly IDialogService _dialogService;
    private readonly IEnvironmentInfoProvider _environmentInfoProvider;
    private readonly IManageTextExpansion _manageTextExpansion;
    private int _actionGeneration;

    public TextExpansionViewModel(
        IManageTextExpansion manageTextExpansion,
        IDialogService dialogService,
        IEnvironmentInfoProvider environmentInfoProvider,
        ILocalizationService localizationService,
        IUiDispatcher? uiDispatcher = null)
        : base(localizationService, "TextExpansion", uiDispatcher)
    {
        _manageTextExpansion = manageTextExpansion ?? throw new ArgumentNullException(nameof(manageTextExpansion));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _environmentInfoProvider = environmentInfoProvider ?? throw new ArgumentNullException(nameof(environmentInfoProvider));
        LocalizationService.CultureChanged += OnCultureChanged;
    }

    public bool IsPasteMethodVisible => MainWindowPresentationPolicy.IsLinux(_environmentInfoProvider.CurrentEnvironment);

    public bool IsPasteMethodSelectorVisible =>
        IsInsertText && IsPasteMethodVisible && SelectedInsertionMode is TextInsertionMode.Paste;

    public bool IsDirectTypingMethodSelectorVisible =>
        IsInsertText && SelectedInsertionMode is TextInsertionMode.DirectTyping;

    protected override Task InitializeCoreAsync() => LoadExpansionsAsync();

    private async Task LoadExpansionsAsync()
    {
        var loadedExpansions = await _manageTextExpansion.ListAsync(cancellationToken: default).ConfigureAwait(false);

        await RunOnUiThreadAsync(() =>
        {
            Expansions.Clear();
            foreach (var expansion in loadedExpansions)
            {
                Expansions.Add(expansion);
            }

            OnPropertyChanged(nameof(HasExpansions));
            OnPropertyChanged(nameof(ExpansionCountText));
        }).ConfigureAwait(false);
    }

    public async Task RefreshProfileDataAsync()
    {
        try
        {
            await LoadExpansionsAsync().ConfigureAwait(false);
            await RunOnUiThreadAsync(ResetInputs).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportFailure(ex, "StatusInitFailed", "Failed to load text expansions for the active profile");
        }
    }

    private IReadOnlyList<TextInsertionMode> _insertionModes = Enum.GetValues<TextInsertionMode>();
    private IReadOnlyList<PasteMethod> _pasteMethods = Enum.GetValues<PasteMethod>();
    private IReadOnlyList<DirectTypingMethod> _directTypingMethods = Enum.GetValues<DirectTypingMethod>();

    public TextInsertionMode SelectedInsertionMode
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(IsPasteMethodSelectorVisible));
                OnPropertyChanged(nameof(IsDirectTypingMethodSelectorVisible));
            }
        }
    } = TextInsertionMode.Paste;

    public PasteMethod SelectedPasteMethod
    {
        get;
        set => SetProperty(ref field, value);
    } = PasteMethod.CtrlV;

    public DirectTypingMethod SelectedDirectTypingMethod
    {
        get;
        set => SetProperty(ref field, value);
    } = DirectTypingMethod.FastBatch;

    public IEnumerable<TextInsertionMode> InsertionModes => _insertionModes;

    // Expose enum values for UI
    public IEnumerable<PasteMethod> PasteMethods => _pasteMethods;

    public IEnumerable<DirectTypingMethod> DirectTypingMethods => _directTypingMethods;

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        PostToUiThread(() =>
        {
            _insertionModes = Enum.GetValues<TextInsertionMode>();
            _pasteMethods = Enum.GetValues<PasteMethod>();
            _directTypingMethods = Enum.GetValues<DirectTypingMethod>();
            OnPropertyChanged(nameof(ExpansionCountText));
            OnPropertyChanged(nameof(SelectedMacroFileName));
            OnPropertyChanged(nameof(InsertionModes));
            OnPropertyChanged(nameof(PasteMethods));
            OnPropertyChanged(nameof(DirectTypingMethods));
        });
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInsertText))]
    [NotifyPropertyChangedFor(nameof(IsPasteMethodSelectorVisible))]
    [NotifyPropertyChangedFor(nameof(IsDirectTypingMethodSelectorVisible))]
    [NotifyCanExecuteChangedFor(nameof(AddExpansionCommand))]
    [NotifyCanExecuteChangedFor(nameof(BrowseMacroCommand))]
    private bool _isRunMacro;

    public bool IsInsertText
    {
        get => !IsRunMacro;
        set => IsRunMacro = !value;
    }

    partial void OnIsRunMacroChanged(bool value)
    {
        _actionGeneration++;
        if (value)
        {
            ResetTextInputs();
        }
        else
        {
            SelectedMacroFilePath = null;
        }
    }

    public string? SelectedMacroFilePath
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(SelectedMacroFileName));
                AddExpansionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SelectedMacroFileName => SelectedMacroFilePath is { } path
        ? Path.GetFileName(path)
        : Localize("NoFileSelected");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddExpansionCommand))]
    private string _triggerInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddExpansionCommand))]
    private string _replacementInput = string.Empty;

    public ObservableCollection<TextExpansionEntry> Expansions { get; } = new();

    public bool HasExpansions => Expansions.Count > 0;

    public string ExpansionCountText => FormatItemCount(Expansions.Count);

    [RelayCommand(CanExecute = nameof(IsRunMacro))]
    private async Task BrowseMacroAsync()
    {
        var generation = _actionGeneration;
        var path = await _dialogService.ShowOpenFileDialogAsync(
            Localize("OpenMacroDialogTitle"),
            MacroFileFormat.CreateDialogFilters(Localize("OpenMacroDialogFilter"))).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await RunOnUiThreadAsync(() =>
        {
            if (IsDisposed || generation != _actionGeneration)
            {
                ReportStatus(LocalizationService["Automation_StatusFilePickerStale"]);
                return;
            }

            if (!Path.IsPathFullyQualified(path) || !MacroFileFormat.HasMacroExtension(path))
            {
                ReportStatus(Localize("StatusInvalidMacroFile"));
                return;
            }

            SelectedMacroFilePath = path;
        }).ConfigureAwait(false);
    }

    private bool CanAddExpansion()
    {
        return !string.IsNullOrWhiteSpace(TriggerInput) &&
               (IsRunMacro ? SelectedMacroFilePath is not null : !string.IsNullOrWhiteSpace(ReplacementInput));
    }

    [RelayCommand(CanExecute = nameof(CanAddExpansion))]
    private async Task AddExpansionAsync()
    {
        if (!CanAddExpansion())
        {
            return;
        }

        var newExpansion = IsRunMacro
            ? new TextExpansionEntry(TriggerInput, string.Empty) { MacroFilePath = SelectedMacroFilePath }
            : new TextExpansionEntry(TriggerInput, ReplacementInput, isEnabled: true,
                SelectedPasteMethod, SelectedInsertionMode, SelectedDirectTypingMethod);

        try
        {
            var addedExpansion = await _manageTextExpansion.AddAsync(newExpansion, profileIdentifier: null, default).ConfigureAwait(false);
            await RunOnUiThreadAsync(() => AddExpansionToUi(addedExpansion)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportFailure(ex, "StatusAddFailed", "Failed to add text expansion");
        }
    }

    [RelayCommand]
    private async Task RemoveExpansionAsync(TextExpansionEntry? expansion)
    {
        if (expansion is null)
        {
            return;
        }

        var confirmed = await _dialogService.ShowConfirmationAsync(
            Localize("DeleteTitle"),
            FormatLocalized("DeleteMessage", expansion.Trigger)).ConfigureAwait(false);

        if (!confirmed || !Expansions.Contains(expansion))
        {
            return;
        }

        try
        {
            _ = await _manageTextExpansion.RemoveAsync(expansion.Trigger, cancellationToken: default).ConfigureAwait(false);
            await RunOnUiThreadAsync(() => RemoveExpansionFromUi(expansion)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportFailure(ex, "StatusRemoveFailed", "Failed to remove text expansion");
        }
    }

    [RelayCommand]
    private async Task ToggleExpansionAsync(TextExpansionEntry? expansion)
    {
        if (expansion is null || !Expansions.Contains(expansion))
        {
            return;
        }

        try
        {
            var updated = await _manageTextExpansion.SetEnabledAsync(expansion.Trigger, !expansion.IsEnabled, cancellationToken: default).ConfigureAwait(false);
            await RunOnUiThreadAsync(() => ReplaceExpansion(expansion, updated)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A fresh row rebinds the checkbox to the unchanged value after a rejected click.
            await RunOnUiThreadAsync(() => ReplaceExpansion(expansion, AutomationTaskSnapshots.Copy(expansion))).ConfigureAwait(false);
            ReportFailure(ex, "StatusToggleFailed", "Failed to change text expansion state");
        }
    }

    private void ReplaceExpansion(TextExpansionEntry original, TextExpansionEntry replacement)
    {
        var index = Expansions.IndexOf(original);
        if (index >= 0)
        {
            Expansions[index] = replacement;
        }
    }

    private void AddExpansionToUi(TextExpansionEntry expansion)
    {
        Expansions.Insert(0, expansion);

        OnPropertyChanged(nameof(HasExpansions));
        OnPropertyChanged(nameof(ExpansionCountText));
        ResetInputs();
    }

    private void RemoveExpansionFromUi(TextExpansionEntry expansion)
    {
        _ = Expansions.Remove(expansion);
        OnPropertyChanged(nameof(HasExpansions));
        OnPropertyChanged(nameof(ExpansionCountText));
    }

    private void ResetInputs()
    {
        TriggerInput = string.Empty;
        IsRunMacro = false;
        ResetTextInputs();
    }

    private void ResetTextInputs()
    {
        ReplacementInput = string.Empty;
        SelectedInsertionMode = TextInsertionMode.Paste;
        SelectedPasteMethod = PasteMethod.CtrlV;
        SelectedDirectTypingMethod = DirectTypingMethod.FastBatch;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            LocalizationService.CultureChanged -= OnCultureChanged;
        }

        base.Dispose(disposing);
    }
}
