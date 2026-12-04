using System.Windows;
using System.Windows.Input;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>The window of the game history: finished matches, their legs and the visits of a leg. Only builds the view; the content comes from <see cref="HistoryViewModel"/>.</summary>
public partial class HistoryWindow : Window
{
    public HistoryWindow(HistoryViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        if (!viewModel.ShowList)
        {
            // Opened for one match: the page of the match gets the whole window.
            ListPanel.Visibility = Visibility.Collapsed;
            ListColumn.MinWidth = 0;
            ListColumn.Width = new GridLength(0);
            GapColumn.Width = new GridLength(0);
            MinWidth = 520;
            Width = 760;
        }
    }

    // A click chooses the leg here and nowhere else: the ListBox would also choose whatever comes under the pointer while the button is down
    // (the page can move after a click), and the click would be a different leg. The keyboard keeps working as usual.
    private void OnLegMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: HistoryLegRow leg } && DataContext is HistoryViewModel viewModel)
        {
            viewModel.SelectedLeg = leg;
            e.Handled = true;
        }
    }
}
