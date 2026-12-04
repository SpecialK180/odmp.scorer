using System.Windows;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>The settings dialog. The only code here hands the typed token to the view model: a password box cannot be bound.</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnTokenChanged(object sender, RoutedEventArgs e) => _viewModel.Token = TokenBox.Password;
}
