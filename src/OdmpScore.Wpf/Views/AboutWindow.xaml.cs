using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using OdmpScore.Odmp;
using OdmpScore.Storage;

namespace OdmpScore.Wpf.Views;

/// <summary>The info dialog: version, repository and the like. Nothing here changes any data.</summary>
public partial class AboutWindow : Window
{
    private const string RepositoryUrl = AppSettings.DefaultUpdateUrl;
    private const string ReleasesUrl = RepositoryUrl + "/releases";

    public AboutWindow(string dataFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        InitializeComponent();

        VersionText.Text = AppServices.Version;
        ProtocolText.Text = OdmpProtocol.V1;
        RuntimeText.Text = $"{RuntimeInformation.FrameworkDescription} ({RuntimeInformation.RuntimeIdentifier})";
        RepositoryText.Text = RepositoryUrl;
        ReleasesText.Text = ReleasesUrl;
        DataFolderText.Text = dataFolder;

        Open(RepositoryLink, RepositoryUrl);
        Open(ReleasesLink, ReleasesUrl);
        Open(DataFolderLink, dataFolder);

        CloseButton.Click += (_, _) => Close();
        CopyButton.Click += (_, _) => Copy(dataFolder);
    }

    // A link opens in the browser or the file manager; a failure is of no concern to the program.
    private static void Open(Hyperlink link, string target)
    {
        link.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                // Nothing to open it with: the text stays readable and can be copied.
            }
        };
    }

    private static void Copy(string dataFolder)
    {
        try
        {
            Clipboard.SetText($"OdmpScore {AppServices.Version}\n{RuntimeInformation.FrameworkDescription}\n{RepositoryUrl}\n{dataFolder}");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The clipboard is in use by another program.
        }
    }
}
