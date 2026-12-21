using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using CrossMacro.Core.Models.Automation.TextExpansion;
using CrossMacro.UI.Views.Tabs;

namespace CrossMacro.UI.Tests.Views.Tabs;

[Collection(TestCollections.HeadlessStartup)]
public sealed class TextExpansionTabViewTests
{
    [Fact]
    public Task EnablingMissingMacro_LeavesCacheDisabledAndRestoresUncheckedRow() =>
        HeadlessTestRunner.RunAsync(async token =>
        {
            using var directory = new TempDirectory();
            var cached = new TextExpansionEntry(":open", "", isEnabled: false)
            {
                MacroFilePath = directory.Combine("missing.macro"),
            };
            var store = Substitute.For<ITextExpansionStore>();
            _ = store.IsLoaded.Returns(returnThis: true);
            _ = store.GetCurrent().Returns(_ => new List<TextExpansionEntry> { cached });
            using var vm = new TextExpansionViewModel(UiAutomationTestComposition.Create(store), Substitute.For<IDialogService>(),
                Substitute.For<IEnvironmentInfoProvider>(), TestLocalization.Bracketed(), ImmediateUiDispatcher.Instance);
            await vm.InitializeAsync();
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            var view = new TextExpansionTabView { DataContext = vm };
            var window = new Window { Content = view, Width = 700, Height = 800 };
            window.Show();

            try
            {
                token.ThrowIfCancellationRequested();
                window.UpdateLayout();
                var toggle = Assert.Single(view.GetVisualDescendants().OfType<CheckBox>());
                Assert.False(toggle.IsChecked);
                toggle.SetCurrentValue(CheckBox.IsCheckedProperty, value: true);
                Assert.False(cached.IsEnabled);
                await Assert.IsAssignableFrom<IAsyncRelayCommand>(toggle.Command).ExecuteAsync(toggle.CommandParameter);
                window.UpdateLayout();

                Assert.False(Assert.Single(view.GetVisualDescendants().OfType<CheckBox>()).IsChecked);
                Assert.False(cached.IsEnabled);
                await store.DidNotReceive().SaveAsync(Arg.Any<IEnumerable<TextExpansionEntry>>());
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public Task ChoosingRunMacro_ReplacesTextOptionsWithPickerAndSavesMacroRow() =>
        HeadlessTestRunner.RunAsync(async token =>
        {
            using var directory = new TempDirectory();
            var path = directory.WriteFile("demo.macro");
            var dialog = Substitute.For<IDialogService>();
            _ = dialog.ShowOpenFileDialogAsync(Arg.Any<string>(), Arg.Is<IReadOnlyList<FileDialogFilter>>(
                filters => filters.Single().Extensions.Single() == "macro")).Returns(path);
            var store = Substitute.For<ITextExpansionStore>();
            _ = store.LoadAsync().Returns(new List<TextExpansionEntry>());
            var environment = Substitute.For<IEnvironmentInfoProvider>();
            _ = environment.CurrentEnvironment.Returns(DisplayEnvironment.LinuxX11);
            using var vm = new TextExpansionViewModel(UiAutomationTestComposition.Create(store), dialog,
                environment, TestLocalization.Bracketed(), ImmediateUiDispatcher.Instance);
            Avalonia.Application.Current!.Styles.Add(new FluentTheme());
            var view = new TextExpansionTabView { DataContext = vm };
            var window = new Window { Content = view, Width = 700, Height = 800 };
            window.Show();

            try
            {
                var insert = view.FindControl<RadioButton>("InsertTextAction")!;
                var run = view.FindControl<RadioButton>("RunMacroAction")!;
                var replacement = view.FindControl<TextBox>("ReplacementText")!;
                var insertion = view.FindControl<StackPanel>("InsertionModeSelector")!;
                var paste = view.FindControl<StackPanel>("PasteMethodSelector")!;
                var picker = view.FindControl<StackPanel>("MacroPicker")!;
                var browse = view.FindControl<Button>("BrowseMacroButton")!;
                var add = view.FindControl<Button>("AddExpansionButton")!;
                await HeadlessTestRunner.WaitUntilAsync(() => insert.IsChecked is true, token);
                Assert.False(picker.IsVisible);
                Assert.True(paste.IsVisible);
                view.FindControl<TextBox>("TriggerText")!.SetCurrentValue(TextBox.TextProperty, ":open");
                replacement.SetCurrentValue(TextBox.TextProperty, "old text");
                Assert.True(add.IsEffectivelyEnabled);

                run.SetCurrentValue(RadioButton.IsCheckedProperty, value: true);
                Assert.False(insert.IsChecked);
                Assert.False(replacement.IsEffectivelyVisible);
                Assert.False(insertion.IsVisible);
                Assert.False(paste.IsVisible);
                Assert.True(picker.IsVisible);
                Assert.False(add.IsEffectivelyEnabled);
                await Assert.IsAssignableFrom<IAsyncRelayCommand>(browse.Command).ExecuteAsync(browse.CommandParameter);
                Assert.True(add.IsEffectivelyEnabled);
                Assert.Equal("demo.macro", view.FindControl<TextBlock>("MacroFileName")!.Text);

                await Assert.IsAssignableFrom<IAsyncRelayCommand>(add.Command).ExecuteAsync(add.CommandParameter);
                var saved = Assert.Single(vm.Expansions);
                Assert.Equal(":open", saved.Trigger);
                Assert.Equal(path, saved.MacroFilePath);
                Assert.Empty(saved.Replacement);
                var list = view.GetVisualDescendants().OfType<ItemsControl>()
                    .Single(control => ReferenceEquals(control.ItemsSource, vm.Expansions));
                Assert.True(list.IsEffectivelyVisible);
                Assert.Same(saved, Assert.Single(list.Items));
                Assert.True(insert.IsChecked);
                Assert.True(replacement.IsEffectivelyVisible);
                Assert.True(insertion.IsVisible);
                Assert.True(paste.IsVisible);
                Assert.False(picker.IsVisible);
                Assert.False(add.IsEffectivelyEnabled);

                window.UpdateLayout();
                var row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
                var visibleText = row.GetVisualDescendants().OfType<TextBlock>()
                    .Where(block => block.IsEffectivelyVisible).Select(block => block.Text).ToArray();
                Assert.Contains(":open", visibleText, StringComparer.Ordinal);
                Assert.Contains(path, visibleText, StringComparer.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });
}
