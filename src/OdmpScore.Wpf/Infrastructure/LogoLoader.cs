using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OdmpScore.Storage;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>Loads the optional logo (<c>logo.png</c>, else <c>logo.jpg</c>) from the first folder that has a usable one.</summary>
public static class LogoLoader
{
    public const long MaxFileBytes = 1024 * 1024;

    public const int MaxPixels = 2048;

    private static readonly string[] FileNames = ["logo.png", "logo.jpg"];

    /// <summary>Where the logo is looked for: the folder of the operator, then the one next to the program.</summary>
    public static IReadOnlyList<string> Folders(StoragePaths paths) =>
        [paths.LogoDirectory, Path.Combine(AppContext.BaseDirectory, "logo")];

    /// <summary>The frozen logo image, or <c>null</c> when no folder has a file that is an image within the limits.</summary>
    public static ImageSource? Load(IEnumerable<string> directories)
    {
        foreach (var directory in directories)
        {
            foreach (var name in FileNames)
            {
                if (TryLoad(Path.Combine(directory, name)) is { } image)
                {
                    return image;
                }
            }
        }

        return null;
    }

    private static BitmapImage? TryLoad(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > MaxFileBytes)
            {
                return null;
            }

            using var memory = new MemoryStream(File.ReadAllBytes(path));

            // The header tells the size; a small file can still unpack to a huge picture.
            var frame = BitmapDecoder.Create(memory, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth > MaxPixels || frame.PixelHeight > MaxPixels)
            {
                return null;
            }

            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        // WIC reports damaged files as COMException (an ExternalException) or, for odd headers, OverflowException.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or ExternalException or OverflowException)
        {
            return null;
        }
    }
}
