using System.Windows;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>The window with the matches behind one row of the player statistics. Only builds the view; the content comes from <see cref="PlayerMatchesViewModel"/>.</summary>
public partial class PlayerMatchesWindow : Window
{
    private readonly PlayerMatchesViewModel _viewModel;

    public PlayerMatchesWindow(PlayerMatchesViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        BoardColumn.Visibility = viewModel.ShowBoard ? Visibility.Visible : Visibility.Collapsed;
    }

    // A double click on a match (or Enter) opens its page: statistics, legs and the visits of a leg.
    private void OnRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = System.Windows.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is System.Windows.Controls.DataGridRow { Item: PlayerMatchRow row })
            {
                OpenMatch(row);
                e.Handled = true;
                return;
            }
        }
    }

    private void OnTableKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && Table.SelectedItem is PlayerMatchRow row)
        {
            OpenMatch(row);
            e.Handled = true;
        }
    }

    private void OpenMatch(PlayerMatchRow row)
    {
        if (_viewModel.OpenMatch(row) is not { } detail)
        {
            return;
        }

        new HistoryWindow(detail)
        {
            Owner = this,
            Title = $"{row.PlayedText} · {row.Opponent}",
        }.Show();
    }
}
