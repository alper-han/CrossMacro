using CrossMacro.UI.Controls;
using CrossMacro.UI.Views.Tabs;

namespace CrossMacro.UI.Tests.Views.Tabs;

[Collection(TestCollections.HeadlessStartup)]
public sealed class ShortcutTabViewTests
{
    [Fact]
    public Task HotkeyValidation_FollowsTheCurrentDataContext() =>
        HeadlessTestRunner.RunAsync(async token =>
        {
            using var viewModel = CreateViewModel();
            var view = new ShortcutTabView();
            var window = new Window { Content = view };
            window.Show();

            try
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { });
                var capture = view.FindControl<HotkeyCapture>("HotkeyInput");
                Assert.NotNull(capture);
                Assert.Null(capture.ValidationFunc);

                view.DataContext = viewModel;
                Assert.NotNull(capture.ValidationFunc);

                view.DataContext = null;
                Assert.Null(capture.ValidationFunc);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData(560)]
    [InlineData(1440)]
    public Task BothTriggers_BrowseAndWindowRuleActionsShareOneColumn(int width) =>
        HeadlessTestRunner.RunAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            var styles = Avalonia.Application.Current!.Styles;
            styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
            var appStyles = new Uri("avares://CrossMacro.UI.Core/Styles/AppStyles.axaml");
            styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(appStyles) { Source = appStyles });
            using var vm = CreateViewModel();
            vm.SelectedTask = new ShortcutTaskEditor { RunOnRelease = true };
            var view = new ShortcutTabView { DataContext = vm };
            var window = new Window { Content = view, Width = width, Height = 850 };
            window.Show();
            try
            {
                window.UpdateLayout();
                var press = view.FindControl<Button>("BrowsePressMacroButton")!;
                var release = view.FindControl<Button>("BrowseReleaseMacroButton")!;
                var rule = view.FindControl<Button>("AddWindowRuleButton")!;
                Assert.True(press.Bounds.Width > 0);
                Assert.Equal(press.Bounds.Size, release.Bounds.Size);
                Assert.Equal(press.Bounds.Size, rule.Bounds.Size);
                Assert.Equal(press.TranslatePoint(default, view)!.Value.X, rule.TranslatePoint(default, view)!.Value.X);
            }
            finally
            {
                window.Close();
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task Triggers_KeepTheirOwnPickersAndOnlyPressAloneCanLoop() =>
        HeadlessTestRunner.RunAsync(async token =>
        {
            using var viewModel = CreateViewModel();
            var editor = new ShortcutTaskEditor { MacroFilePath = "single.macro", LoopEnabled = true };
            viewModel.SelectedTask = editor;
            var view = new ShortcutTabView { DataContext = viewModel };
            var window = new Window { Content = view, Width = 700, Height = 800 };
            window.Show();

            try
            {
                var release = view.FindControl<CheckBox>("OnReleaseTrigger")!;
                var press = view.FindControl<CheckBox>("OnPressTrigger")!;
                var firstPicker = view.FindControl<StackPanel>("PressMacroPicker")!;
                var held = view.FindControl<RadioButton>("WhileHeldLoop")!;
                var toggle = view.FindControl<RadioButton>("ToggleLoop")!;
                var count = view.FindControl<StackPanel>("LoopCountControls")!;
                var loop = view.FindControl<CheckBox>("LoopPlaybackCheckBox")!;
                var loopControls = view.FindControl<StackPanel>("LoopControls")!;
                var secondPicker = view.FindControl<StackPanel>("ReleaseMacroPicker")!;
                await HeadlessTestRunner.WaitUntilAsync(() => loop.IsChecked is true, token);

                Assert.True(toggle.IsChecked);
                held.SetCurrentValue(RadioButton.IsCheckedProperty, value: true);
                Assert.True(editor.ToCore().RunWhileHeld);
                Assert.False(editor.ToCore().LoopEnabled);
                Assert.False(count.IsVisible);
                toggle.SetCurrentValue(RadioButton.IsCheckedProperty, value: true);
                Assert.True(count.IsVisible);
                Assert.True(editor.ToCore().LoopEnabled);
                Assert.False(editor.ToCore().RunWhileHeld);

                release.SetCurrentValue(CheckBox.IsCheckedProperty, value: true);
                Assert.True(press.IsChecked);
                Assert.False(loop.IsVisible);
                Assert.False(loopControls.IsVisible);
                Assert.True(firstPicker.IsVisible);
                Assert.True(secondPicker.IsVisible);
                Assert.Equal("single.macro", view.FindControl<TextBlock>("PressMacroFileName")!.Text);

                editor.ReleaseMacroFilePath = "up.macro";
                press.SetCurrentValue(CheckBox.IsCheckedProperty, value: false);
                Assert.False(firstPicker.IsVisible);
                Assert.True(secondPicker.IsVisible);
                Assert.Equal("up.macro", view.FindControl<TextBlock>("ReleaseMacroFileName")!.Text);
                Assert.Equal("up.macro", editor.ToCore().MacroFilePath);

                release.SetCurrentValue(CheckBox.IsCheckedProperty, value: false);
                Assert.True(press.IsChecked);
                Assert.True(firstPicker.IsVisible);
                Assert.False(secondPicker.IsVisible);
                Assert.Equal("single.macro", editor.ToCore().MacroFilePath);
                Assert.True(loop.IsVisible);
                Assert.False(loop.IsChecked);
            }
            finally
            {
                window.Close();
            }
        });

    private static ShortcutViewModel CreateViewModel()
    {
        var localization = Substitute.For<ILocalizationService>();
        _ = localization.CurrentCulture.Returns(CultureInfo.InvariantCulture);
        _ = localization[Arg.Any<string>()].Returns(call => call.Arg<string>() + " {0}");
        var runtime = Substitute.For<IShortcutService>();
        _ = runtime.Tasks.Returns(new ObservableCollection<ShortcutTask>());
        return new ShortcutViewModel(
            Substitute.For<IManageRunnableAutomationTasks<ShortcutTask>>(),
            runtime,
            Substitute.For<IDialogService>(),
            Substitute.For<IGlobalHotkeyService>(),
            localization,
            new AcceptingShortcutHotkeyNormalizer(),
            uiDispatcher: new SerializedUiDispatcher());
    }
}
