using System.IO;
using System.Windows;
using Microsoft.Win32;
using OdmpScore.Wpf.Resources;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>The window in which the colours of the own scheme are changed; every change is shown live (see <see cref="ColorEditorViewModel.Changed"/>).</summary>
public partial class ColorEditorWindow : Window
{
    private readonly ColorEditorViewModel _model;

    public ColorEditorWindow(ColorEditorViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        InitializeComponent();
        DataContext = model;
        OkButton.Click += (_, _) => DialogResult = true;
        ExportButton.Click += (_, _) => Export();
        ImportButton.Click += (_, _) => Import();
    }

    private static string Filter => Strings.Get("ColorEditor.Filter");

    private void Export()
    {
        var dialog = new SaveFileDialog { Filter = Filter, FileName = "colours.json", DefaultExt = ".json" };
        if (dialog.ShowDialog(this) == true)
        {
            File.WriteAllText(dialog.FileName, _model.Export());
        }
    }

    private void Import()
    {
        var dialog = new OpenFileDialog { Filter = Filter };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Strings.Get("App.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_model.TryImport(text))
        {
            MessageBox.Show(this, Strings.Get("ColorEditor.ImportFailed"), Strings.Get("App.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
