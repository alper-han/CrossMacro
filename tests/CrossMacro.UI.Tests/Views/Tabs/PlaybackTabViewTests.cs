using Avalonia.Themes.Fluent;
using CrossMacro.UI.Tests.ViewModels;
using CrossMacro.UI.Views.Tabs;

namespace CrossMacro.UI.Tests.Views.Tabs;

[Collection(TestCollections.HeadlessStartup)]
public sealed class PlaybackTabViewTests
{
    [Fact]
    public Task PlayAndStopButtons_ShowTheCurrentPlaybackHotkey() =>
        HeadlessTestRunner.RunAsync(async token =>
        {
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            var finishPlayback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = Substitute.For<IMacroPlayer>();
            player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
                .Returns(finishPlayback.Task);
            using var harness = MainWindowHarness.Create(macroPlayer: player);
            harness.Playback.CountdownSeconds = 0;
            harness.Playback.IsLooping = false;
            harness.Files.SetMacro(new MacroSequence
            {
                Name = "Hotkey label",
                Events = { new MacroEvent { Type = EventType.KeyPress, KeyCode = 30 } },
            });
            var view = new PlaybackTabView { DataContext = harness.Playback };
            var window = new Window { Content = view, Width = 700, Height = 900 };
            window.Show();

            try
            {
                var play = view.FindControl<TextBlock>("PlayHotkeyText");
                var stop = view.FindControl<TextBlock>("StopHotkeyText");
                Assert.NotNull(play);
                Assert.NotNull(stop);
                Assert.True(play.IsEffectivelyVisible);
                Assert.Equal("(F9)", play.Text);

                harness.Settings.PlaybackHotkey = "Ctrl+Alt+P";
                Assert.Equal("(Ctrl+Alt+P)", play.Text);

                var playback = harness.Playback.PlayMacroAsync();
                try
                {
                    await HeadlessTestRunner.WaitUntilAsync(() => harness.Playback.IsPlaying, token);
                    Assert.False(play.IsEffectivelyVisible);
                    Assert.True(stop.IsEffectivelyVisible);
                    Assert.Equal("(Ctrl+Alt+P)", stop.Text);

                    harness.Settings.PlaybackHotkey = "F7";
                    Assert.Equal("(F7)", stop.Text);

                    harness.Settings.PlaybackHotkey = string.Empty;
                    Assert.False(stop.IsVisible);
                }
                finally
                {
                    finishPlayback.TrySetResult();
                    await playback.WaitAsync(token);
                }
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public Task MacroCard_ShowsWhatPlayWillRun() =>
        HeadlessTestRunner.RunAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            using var harness = MainWindowHarness.Create();
            var view = new PlaybackTabView { DataContext = harness.Playback };
            var window = new Window { Content = view, Width = 700, Height = 900 };
            window.Show();

            try
            {
                var caption = view.FindControl<TextBlock>("TargetMacroCaption")!;
                var name = view.FindControl<TextBlock>("TargetMacroName")!;
                Assert.NotNull(caption);
                Assert.NotNull(name);
                AssertCard("[Playback_NoMacroSelected]", macroName: null);

                harness.Files.SetMacro(CreateMacro("First"));
                harness.Files.SetMacro(CreateMacro("Second"));
                AssertCard("[Playback_MacroToPlay]", "Second");

                harness.Files.SelectedMacroItem = harness.Files.LoadedMacros[0];
                AssertCard("[Playback_MacroToPlay]", "First");

                harness.Files.MacroName = "Renamed";
                AssertCard("[Playback_MacroToPlay]", "Renamed");

                harness.Files.IsSequentialCycleMode = true;
                AssertCard("[Playback_SequenceStartMacro] 2", "Renamed");

                harness.Files.SelectedMacroItem = null;
                AssertCard("[Playback_SequenceStartMacro] 2", "Renamed");

                harness.LoadedMacroSession.RemoveMacro(harness.Files.LoadedMacros[0]);
                AssertCard("[Playback_SequenceStartMacro] 1", "Second");

                harness.Files.IsSelectedOnlyMode = true;
                AssertCard("[Playback_NoMacroSelected]", macroName: null);

                void AssertCard(string expectedCaption, string? macroName)
                {
                    Assert.Equal(expectedCaption, caption.Text);
                    Assert.Equal(macroName is not null, name.IsVisible);
                    Assert.Equal(macroName, name.Text);
                }
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task MacroCard_DuringSequence_FollowsTheMacroBeingPlayed() =>
        HeadlessTestRunner.RunAsync(async token =>
        {
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = Substitute.For<IMacroPlayer>();
            player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
                .Returns(finishFirst.Task, finishSecond.Task);
            using var harness = MainWindowHarness.Create(macroPlayer: player);
            harness.UiDispatcher.Target = AvaloniaUiDispatcher.Instance;
            harness.Playback.CountdownSeconds = 0;
            harness.Playback.IsLooping = false;
            harness.Files.SetMacro(CreateMacro("First"));
            harness.Files.SetMacro(CreateMacro("Second"));
            harness.Files.SelectedMacroItem = harness.Files.LoadedMacros[0];
            harness.Files.IsSequentialCycleMode = true;
            var view = new PlaybackTabView { DataContext = harness.Playback };
            var window = new Window { Content = view, Width = 700, Height = 900 };
            window.Show();

            try
            {
                var caption = view.FindControl<TextBlock>("TargetMacroCaption")!;
                var name = view.FindControl<TextBlock>("TargetMacroName")!;
                var playback = harness.Playback.PlayMacroAsync();
                try
                {
                    await HeadlessTestRunner.WaitUntilAsync(() => caption.Text is "[Playback_NowPlaying]", token);
                    Assert.Equal("First", name.Text);

                    _ = harness.LocalizationService["Playback_NowPlaying"].Returns("[Translated]");
                    harness.LocalizationService.CultureChanged += Raise.Event<EventHandler>(harness.LocalizationService, EventArgs.Empty);
                    await HeadlessTestRunner.WaitUntilAsync(() => caption.Text is "[Translated]", token);

                    harness.Files.SetMacro(CreateMacro("Added while playing"));
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background, token);
                    Assert.Equal("First", name.Text);

                    finishFirst.TrySetResult();
                    await HeadlessTestRunner.WaitUntilAsync(() => name.Text is "Second", token);
                    Assert.Equal("[Translated]", caption.Text);
                }
                finally
                {
                    finishFirst.TrySetResult();
                    finishSecond.TrySetResult();
                    await playback.WaitAsync(token);
                }

                await HeadlessTestRunner.WaitUntilAsync(() => caption.Text is "[Playback_SequenceStartMacro] 3", token);
                Assert.Equal("First", name.Text);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public Task PlayButton_WhenSettingsNeedScrolling_StaysVisible() =>
        HeadlessTestRunner.RunAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            using var harness = MainWindowHarness.Create();
            harness.Playback.IsLooping = true;
            harness.Files.SetMacro(CreateMacro("Pinned"));
            var view = new PlaybackTabView { DataContext = harness.Playback };
            var window = new Window { Content = view, Width = 500, Height = 400 };
            window.Show();

            try
            {
                window.UpdateLayout();
                var scroll = view.FindControl<ScrollViewer>("PlaybackSettingsScroll");
                Assert.NotNull(scroll);
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                var play = view.FindControl<TextBlock>("PlayHotkeyText")!;
                var bottom = play.TranslatePoint(new Point(0, play.Bounds.Height), window)!.Value.Y;

                Assert.InRange(bottom, scroll.Bounds.Height, window.ClientSize.Height);
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });

    private static MacroSequence CreateMacro(string name) => new()
    {
        Name = name,
        Events = { new MacroEvent { Type = EventType.KeyPress, KeyCode = 30 } },
    };
}
