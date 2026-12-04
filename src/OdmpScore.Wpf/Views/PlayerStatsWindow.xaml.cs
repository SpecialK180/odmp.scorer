using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OdmpScore.Wpf.Resources;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>
/// The window of the player statistics over the whole history. The content comes from <see cref="PlayerStatsViewModel"/>; the window only
/// builds the view, shows the period column while the rows are grouped, lets the columns be switched on and off and saves the table as CSV.
/// </summary>
public partial class PlayerStatsWindow : Window
{
    private readonly PlayerStatsViewModel _viewModel;

    public PlayerStatsWindow(PlayerStatsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelChanged;
        ShowPeriod();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerStatsViewModel.IsGrouped))
        {
            ShowPeriod();
        }
    }

    // The period column is only there while the rows are split by period; the user's own choice for it does not outlive the grouping.
    private void ShowPeriod() => PeriodColumn.Visibility = _viewModel.IsGrouped ? Visibility.Visible : Visibility.Collapsed;

    // A double click on a row opens the matches it is made of; one on a column head or an empty area does nothing.
    private void OnRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = System.Windows.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is DataGridRow { Item: PlayerStatRow row })
            {
                new PlayerMatchesWindow(_viewModel.DrillDown(row)) { Owner = this }.Show();
                e.Handled = true;
                return;
            }
        }
    }

    private void OnColumnsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ColumnsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var column in Table.Columns.Where(c => c != PeriodColumn))
        {
            var item = new MenuItem { Header = column.Header?.ToString(), IsCheckable = true, StaysOpenOnClick = true, IsChecked = column.Visibility == Visibility.Visible };
            var captured = column;
            item.Click += (_, _) =>
            {
                // At least the first column (the player) stays.
                if (!item.IsChecked && Table.Columns.Count(c => c.Visibility == Visibility.Visible) <= 1)
                {
                    item.IsChecked = true;
                    return;
                }

                captured.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
            };
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = Strings.Get("PlayerStats.Export.Filter"),
            FileName = "player-statistics.csv",
            DefaultExt = ".csv",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, _viewModel.BuildCsv(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
