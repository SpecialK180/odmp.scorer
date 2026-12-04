using System.Windows.Input;
using OdmpScore.Storage;
using OdmpScore.Wpf.Input;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public class ShortcutTests
{
    // --- Key text ---

    [Theory]
    [InlineData("F5", "F5", false, false, false)]
    [InlineData("ctrl+f5", "F5", true, false, false)]
    [InlineData("Ctrl + Shift + A", "A", true, false, true)]
    [InlineData("Alt+Shift+Ctrl+7", "7", true, true, true)]
    public void Key_text_is_read_with_modifiers_in_any_order(string text, string key, bool ctrl, bool alt, bool shift)
    {
        var parsed = ShortcutKeyText.Parse(text);

        Assert.Equal(new ShortcutKey(key, ctrl, alt, shift), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+A")]
    [InlineData("F25")]
    [InlineData("ß")]
    public void Key_text_that_cannot_be_bound_is_refused(string? text) => Assert.Null(ShortcutKeyText.Parse(text));

    [Fact]
    public void Formatted_key_text_reads_back_to_the_same_key()
    {
        var key = new ShortcutKey("F9", Ctrl: true, Alt: true, Shift: true);

        Assert.Equal("Ctrl+Alt+Shift+F9", ShortcutKeyText.Format(key));
        Assert.Equal(key, ShortcutKeyText.Parse(ShortcutKeyText.Format(key)));
    }

    [Fact]
    public void Pressed_keys_become_bindable_keys_and_modifiers_alone_do_not()
    {
        Assert.Equal(new ShortcutKey("5"), ShortcutKeyConverter.From(Key.D5, ModifierKeys.None));
        Assert.Equal(new ShortcutKey("5"), ShortcutKeyConverter.From(Key.NumPad5, ModifierKeys.None));
        Assert.Equal(new ShortcutKey("Z", Ctrl: true), ShortcutKeyConverter.From(Key.Z, ModifierKeys.Control));
        Assert.Equal(new ShortcutKey("F11"), ShortcutKeyConverter.From(Key.F11, ModifierKeys.None));
        Assert.Null(ShortcutKeyConverter.From(Key.LeftCtrl, ModifierKeys.Control));
    }

    // --- Dispatcher ---

    [Fact]
    public void Ctrl_F3_toggles_full_screen_so_it_can_always_be_left()
    {
        var vm = new MainViewModel();
        var dispatcher = new ShortcutDispatcher(vm, DefaultShortcuts.Create);

        Assert.True(dispatcher.Execute(new ShortcutKey("F3", Ctrl: true)));
        Assert.True(vm.Fullscreen);
        Assert.True(dispatcher.Execute(new ShortcutKey("F3", Ctrl: true)));

        Assert.False(vm.Fullscreen);
    }

    [Fact]
    public void A_key_without_a_binding_does_nothing()
    {
        var dispatcher = new ShortcutDispatcher(new MainViewModel(), () => []);

        Assert.False(dispatcher.Execute(new ShortcutKey("F11")));
    }

    [Fact]
    public void Bindings_are_read_at_every_key_press()
    {
        var vm = new MainViewModel();
        IReadOnlyList<ShortcutBinding> list = [];
        var dispatcher = new ShortcutDispatcher(vm, () => list);

        Assert.False(dispatcher.Execute(new ShortcutKey("F8")));
        list = [new ShortcutBinding(ShortcutAction.ToggleFullscreen, new ShortcutKey("F8"))];

        Assert.True(dispatcher.Execute(new ShortcutKey("F8")));
        Assert.True(vm.Fullscreen);
    }

    [Fact]
    public void Plain_letters_and_digits_belong_to_a_text_field_but_function_keys_and_chords_do_not()
    {
        var vm = new MainViewModel();
        IReadOnlyList<ShortcutBinding> list =
        [
            new(ShortcutAction.ToggleFullscreen, new ShortcutKey("A")),
            new(ShortcutAction.CycleFontSize, new ShortcutKey("B", Ctrl: true)),
            new(ShortcutAction.TogglePanels, new ShortcutKey("F7")),
        ];
        var dispatcher = new ShortcutDispatcher(vm, () => list);

        Assert.False(dispatcher.Execute(new ShortcutKey("A"), typing: true));
        Assert.False(vm.Fullscreen);
        Assert.True(dispatcher.Execute(new ShortcutKey("B", Ctrl: true), typing: true));
        Assert.True(dispatcher.Execute(new ShortcutKey("F7"), typing: true));
    }

    [Fact]
    public void Panels_are_toggled_together()
    {
        var vm = new MainViewModel();
        var dispatcher = new ShortcutDispatcher(vm, DefaultShortcuts.Create);
        var before = vm.ShowLeftStatistics || vm.ShowRightStatistics;

        Assert.True(dispatcher.Execute(new ShortcutKey("P", Ctrl: true)));

        Assert.Equal(!before, vm.ShowLeftStatistics);
        Assert.Equal(!before, vm.ShowRightStatistics);
    }

    [Fact]
    public void Match_actions_do_nothing_without_a_match()
    {
        var dispatcher = new ShortcutDispatcher(new MainViewModel(), DefaultShortcuts.Create);

        Assert.False(dispatcher.Execute(new ShortcutKey("F10")));
        Assert.False(dispatcher.Execute(new ShortcutKey("Z", Ctrl: true)));
        Assert.False(dispatcher.Execute(new ShortcutKey("F1", Ctrl: true)));
    }

    // --- The list in the settings ---

    [Fact]
    public void The_default_list_is_valid_and_comes_back_unchanged()
    {
        var vm = new ShortcutsViewModel(DefaultShortcuts.Create());

        Assert.True(vm.Validate());
        Assert.Equal(DefaultShortcuts.Create(), vm.ToBindings());
    }

    [Fact]
    public void A_key_used_twice_is_reported_and_blocks_saving()
    {
        var vm = new ShortcutsViewModel(DefaultShortcuts.Create());
        vm.Rows.Add(new ShortcutRowViewModel(ShortcutAction.Bust, "F11", string.Empty));

        Assert.False(vm.Validate());
        Assert.Contains("F11", vm.Conflicts, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrong_lines_get_their_own_text()
    {
        var vm = new ShortcutsViewModel([]);
        var badKey = new ShortcutRowViewModel(ShortcutAction.Bust, "Hyper+Q", string.Empty);
        var badValue = new ShortcutRowViewModel(ShortcutAction.ScoreValue, "F1", "181");
        var strayValue = new ShortcutRowViewModel(ShortcutAction.Undo, "F2", "5");
        vm.Rows.Add(badKey);
        vm.Rows.Add(badValue);
        vm.Rows.Add(strayValue);

        Assert.False(vm.Validate());

        Assert.NotEmpty(badKey.Error);
        Assert.NotEmpty(badValue.Error);
        Assert.NotEmpty(strayValue.Error);
    }

    [Fact]
    public void Lines_can_be_added_removed_and_the_default_restored()
    {
        var vm = new ShortcutsViewModel([]);

        vm.AddCommand.Execute(null);
        Assert.Single(vm.Rows);
        vm.RemoveCommand.Execute(vm.Rows[0]);
        Assert.Empty(vm.Rows);
        vm.ResetCommand.Execute(null);

        Assert.Equal(DefaultShortcuts.Create().Count, vm.Rows.Count);
    }
}
