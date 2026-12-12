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
        viewModel.PickLogoFile ??= PickLogo;
    }

    private string? PickLogo()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = OdmpScore.Wpf.Resources.Strings.Get("Settings.Logo.Filter") };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void OnTokenChanged(object sender, RoutedEventArgs e) => _viewModel.Token = TokenBox.Password;
}
