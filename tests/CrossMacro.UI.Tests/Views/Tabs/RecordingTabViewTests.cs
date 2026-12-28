using Avalonia.Themes.Fluent;
using CrossMacro.UI.Tests.ViewModels;
using CrossMacro.UI.Views.Tabs;

namespace CrossMacro.UI.Tests.Views.Tabs;

[Collection(TestCollections.HeadlessStartup)]
public sealed class RecordingTabViewTests
{
    [Fact]
    public Task ToggleButton_ShowsTheCurrentRecordingHotkey_WhileIdleAndRecording() =>
        HeadlessTestRunner.RunAsync(async token =>
        {
            using var harness = MainWindowHarness.Create();
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            var view = new RecordingTabView { DataContext = harness.Recording };
            var window = new Window { Content = view, Width = 700, Height = 800 };
            window.Show();

            try
            {
                var hotkey = view.FindControl<TextBlock>("RecordingHotkeyText");
                Assert.NotNull(hotkey);
                Assert.Equal("(F8)", hotkey.Text);

                harness.Settings.RecordingHotkey = "Ctrl+Alt+R";
                Assert.Equal("(Ctrl+Alt+R)", hotkey.Text);

                await harness.Recording.StartRecordingAsync().WaitAsync(token);
                await HeadlessTestRunner.WaitUntilAsync(() => harness.Recording.IsRecording, token);
                Assert.True(hotkey.IsEffectivelyVisible);
                Assert.Equal("(Ctrl+Alt+R)", hotkey.Text);

                harness.Settings.RecordingHotkey = "F12";
                Assert.Equal("(F12)", hotkey.Text);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public Task ToggleButton_WhenLabelAndHotkeyExceedItsWidth_KeepsTheHotkeyInsideTheButton() =>
        HeadlessTestRunner.RunAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            using var harness = MainWindowHarness.Create();
            harness.Settings.RecordingHotkey = "Ctrl+Shift+Alt+F12";
            var view = new RecordingTabView { DataContext = harness.Recording };
            var window = new Window { Content = view, Width = 600, Height = 800 };
            window.Show();

            try
            {
                window.UpdateLayout();
                var button = view.FindControl<Button>("RecordingToggleButton")!;
                var hotkey = view.FindControl<TextBlock>("RecordingHotkeyText")!;

                var left = hotkey.TranslatePoint(default, button)!.Value.X;

                Assert.True(hotkey.Bounds.Width > 0);
                Assert.InRange(left, 0, button.Bounds.Width - hotkey.Bounds.Width);
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task ToggleButton_WithoutAnAssignedHotkey_HidesTheHotkeyText() =>
        HeadlessTestRunner.RunAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            using var harness = MainWindowHarness.Create();
            var view = new RecordingTabView { DataContext = harness.Recording };
            var window = new Window { Content = view };
            window.Show();

            try
            {
                var hotkey = view.FindControl<TextBlock>("RecordingHotkeyText");
                Assert.NotNull(hotkey);
                Assert.True(hotkey.IsVisible);

                harness.Settings.RecordingHotkey = string.Empty;

                Assert.False(hotkey.IsVisible);
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });
}
