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
}
