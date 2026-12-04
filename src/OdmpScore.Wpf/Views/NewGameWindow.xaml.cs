using System.Windows;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>The dialog for a new game. It reads the names and fixtures of the receiver when it opens and closes when a game was started.</summary>
public partial class NewGameWindow : Window
{
    private readonly NewGameViewModel _viewModel;

    public NewGameWindow(NewGameViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Started += (_, _) =>
        {
            DialogResult = true;
            Close();
        };
        Loaded += async (_, _) => await _viewModel.LoadFromReceiverAsync();
    }
}
