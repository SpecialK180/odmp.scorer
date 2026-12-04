using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OdmpScore.Wpf.Views;

namespace OdmpScore.Wpf.Tests;

/// <summary>Typing in the name field of a player searches the known names and narrows the drop-down list.</summary>
public sealed class NameSearchTests
{
    private static readonly string[] Known = ["Max Smith", "Jane Doe", "Hans Müller", "Maximilian Berg", "Anna Maxwell"];

    [Fact]
    public void Empty_text_offers_every_name()
    {
        Assert.Equal(Known, NameSearch.Filter(Known, "  "));
    }

    [Fact]
    public void A_part_of_a_name_finds_it_regardless_of_case()
    {
        Assert.Equal(["Jane Doe"], NameSearch.Filter(Known, "E DO"));
    }

    [Fact]
    public void Umlauts_match_their_base_letter()
    {
        Assert.Equal(["Hans Müller"], NameSearch.Filter(Known, "muller"));
    }

    [Fact]
    public void Names_that_start_with_the_text_come_first_then_the_others_in_their_order()
    {
        Assert.Equal(["Max Smith", "Maximilian Berg", "Anna Maxwell"], NameSearch.Filter(Known, "max"));
    }

    [Fact]
    public void Every_word_of_the_text_must_occur_in_the_name_in_any_order()
    {
        Assert.Equal(["Hans Müller"], NameSearch.Filter(Known, "mull hans"));
    }

    [Fact]
    public void No_match_gives_an_empty_list()
    {
        Assert.Empty(NameSearch.Filter(Known, "xyz"));
    }

    [Fact]
    public void Typing_narrows_the_list_of_the_field_and_opens_the_drop_down()
    {
        Sta(() =>
        {
            var (window, combo, box) = Show();
            Assert.Equal(Known.Length, combo.Items.Count);

            box.Text = "max";
            Pump();

            Assert.Equal(["Max Smith", "Maximilian Berg", "Anna Maxwell"], combo.Items.Cast<string>());
            Assert.True(combo.IsDropDownOpen);
            Assert.Equal("max", box.Text);
            window.Close();
        });
    }

    [Fact]
    public void Two_fields_with_the_same_names_narrow_independently()
    {
        Sta(() =>
        {
            var names = new List<string>(Known);
            var first = Field(names);
            var second = Field(names);
            var window = new Window { Content = new StackPanel { Children = { first, second } } };
            window.Show();
            Pump();
            var box = (TextBox)first.Template.FindName("PART_EditableTextBox", first);
            box.Focus();

            box.Text = "jane";
            Pump();

            Assert.Single(first.Items);
            Assert.Equal(Known.Length, second.Items.Count);
            window.Close();
        });
    }

    [Fact]
    public void Text_set_by_the_program_does_not_open_the_drop_down()
    {
        Sta(() =>
        {
            var window = new Window { Content = Field(Known) };
            window.Show();
            Pump();
            var combo = (ComboBox)window.Content;

            combo.Text = "Erika";
            Pump();

            Assert.False(combo.IsDropDownOpen);
            window.Close();
        });
    }

    [Fact]
    public void Clearing_the_text_shows_all_names_again()
    {
        Sta(() =>
        {
            var (window, combo, box) = Show();
            box.Text = "jane";
            Pump();
            Assert.Single(combo.Items);

            box.Text = string.Empty;
            Pump();

            Assert.Equal(Known.Length, combo.Items.Count);
            window.Close();
        });
    }

    [Fact]
    public void A_new_list_of_names_replaces_the_old_one()
    {
        Sta(() =>
        {
            var (window, combo, _) = Show();

            NameSearch.SetNames(combo, ["Zoe New"]);
            Pump();

            Assert.Equal(["Zoe New"], combo.Items.Cast<string>());
            window.Close();
        });
    }

    [Fact]
    public void A_field_stays_empty_until_something_is_typed()
    {
        Sta(() =>
        {
            var (window, combo, _) = Show();

            Assert.Equal(string.Empty, combo.Text);
            Assert.Null(combo.SelectedItem);
            window.Close();
        });
    }

    private static ComboBox Field(IEnumerable<string> names)
    {
        var combo = new ComboBox { IsEditable = true };
        NameSearch.SetNames(combo, names);
        return combo;
    }

    private static (Window Window, ComboBox Combo, TextBox Box) Show()
    {
        var combo = Field(Known);
        var window = new Window { Content = combo };
        window.Show();
        Pump();
        var box = (TextBox)combo.Template.FindName("PART_EditableTextBox", combo);
        box.Focus();
        return (window, combo, box);
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("STA test failed.", failure);
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
}
