using Avalonia.VisualTree;
using CrossMacro.Application.Settings;
using CrossMacro.Core.Models.Settings;
using CrossMacro.Core.Services.Runtime;
using CrossMacro.Core.Services.TextExpansion;
using CrossMacro.UI.Themes;
using CrossMacro.UI.ViewModels.Settings;
using CrossMacro.UI.Views.Tabs;

namespace CrossMacro.UI.Tests.Views.Tabs;

[Collection(TestCollections.HeadlessStartup)]
public sealed class SettingsTabViewTests
{
    [Fact]
    public Task ChangingTheLanguage_KeepsTheThemeAndLogLevelSelected() =>
        HeadlessTestRunner.RunAsync(token =>
        {
            Avalonia.Application.Current!.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
            using var viewModel = CreateViewModel(CreateThemeService());
            var view = new SettingsTabView { DataContext = viewModel };
            var window = new Window { Content = view, Width = 900, Height = 1400 };
            window.Show();
            try
            {
                window.UpdateLayout();
                var boxes = view.GetVisualDescendants().OfType<ComboBox>().ToArray();
                var logLevel = boxes.Single(box => box.SelectedItem is LogLevelOption);
                var theme = boxes.Single(box => box.SelectedItem is ThemePreferenceOption);
                var language = boxes.Single(box => box.SelectedItem is LanguageOption);

                foreach (var code in (string[])["tr", "zh", "en"])
                {
                    token.ThrowIfCancellationRequested();
                    language.SelectedItem = viewModel.AvailableLanguages.Single(option => string.Equals(option.Code, code, StringComparison.Ordinal));
                    window.UpdateLayout();

                    Assert.Same(viewModel.LogLevels.Single(option => option.Value is "Information"), logLevel.SelectedItem);
                    Assert.Same(viewModel.SelectedThemeSelection, theme.SelectedItem);
                    Assert.NotNull(theme.SelectedItem);
                    Assert.Equal(viewModel.SelectedLogLevelOption!.DisplayName, ShownText(logLevel));
                    Assert.Equal(viewModel.SelectedThemeSelection!.DisplayName, ShownText(theme));
                }
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task RefreshingThemes_WhenTheSelectedThemeIsGone_ShowsTheCurrentTheme() =>
        HeadlessTestRunner.RunAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            Avalonia.Application.Current!.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
            var themes = CreateThemeService();
            using var viewModel = CreateViewModel(themes);
            var view = new SettingsTabView { DataContext = viewModel };
            var window = new Window { Content = view };
            window.Show();
            try
            {
                window.UpdateLayout();
                var theme = view.GetVisualDescendants().OfType<ComboBox>().Single(box => box.SelectedItem is ThemePreferenceOption);
                _ = themes.AvailableThemes.Returns(["Classic"]);
                _ = themes.CurrentTheme.Returns("Classic");

                viewModel.RefreshThemesCommand.Execute(parameter: null);

                Assert.Equal("Classic", Assert.IsType<ThemePreferenceOption>(theme.SelectedItem).ThemeName);
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });

    private static IThemeService CreateThemeService()
    {
        var themes = Substitute.For<IThemeService>();
        _ = themes.AvailableThemes.Returns(["Classic", "Nord"]);
        _ = themes.CurrentTheme.Returns("Nord");
        return themes;
    }

    private static SettingsViewModel CreateViewModel(IThemeService themes)
    {
        var settings = SettingsServiceSubstitute.Create();
        _ = settings.Current.Returns(new AppSettings { Theme = "Nord", ThemeMode = ThemePreferenceMode.Manual, Language = "en" });
        _ = settings.SaveAfterIdleAsync().Returns(Task.CompletedTask);
        return new SettingsViewModel(
            Substitute.For<IGlobalHotkeyService>(),
            settings,
            Substitute.For<ITextExpansionService>(),
            new HotkeySettings(),
            Substitute.For<IExternalUrlOpener>(),
            Substitute.For<IRuntimeLogLevelService>(),
            themes,
            FakeRuntimeContext.Linux(sessionType: "wayland"),
            new LocalizationService(),
            new SettingsChangeCoordinator(settings),
            uiDispatcher: ImmediateUiDispatcher.Instance);
    }

    private static string? ShownText(ComboBox box) =>
        box.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text))?.Text;
}
