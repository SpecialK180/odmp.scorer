using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OdmpScore.Storage;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>Why a picture was not taken as logo.</summary>
public enum LogoProblem
{
    None,
    NotAnImage,
    TooLarge,
    TooManyPixels,
    CannotCopy,
}

/// <summary>Loads the optional logo (<c>logo.png</c>, else <c>logo.jpg</c>) from the first folder that has a usable one, and puts a chosen picture there.</summary>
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

    /// <summary>Checks the picture and copies it as the logo of the operator, replacing the one there. The original stays untouched.</summary>
    public static LogoProblem Import(string source, string directory)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        var name = extension switch
        {
            ".png" => "logo.png",
            ".jpg" or ".jpeg" => "logo.jpg",
            _ => null,
        };
        if (name is null)
        {
            return LogoProblem.NotAnImage;
        }

        var problem = Read(source, out _);
        if (problem != LogoProblem.None)
        {
            return problem;
        }

        try
        {
            Directory.CreateDirectory(directory);
            File.Copy(source, Path.Combine(directory, name), overwrite: true);

            // Only one file may stay, or the .png would hide a new .jpg.
            foreach (var other in FileNames.Where(n => n != name))
            {
                File.Delete(Path.Combine(directory, other));
            }

            return LogoProblem.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return LogoProblem.CannotCopy;
        }
    }

    /// <summary>Removes the logo of the operator, so the one next to the program or the built-in one shows again. Returns whether it worked.</summary>
    public static bool Remove(string directory)
    {
        try
        {
            foreach (var name in FileNames)
            {
                File.Delete(Path.Combine(directory, name));
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Whether the folder of the operator holds a logo file.</summary>
    public static bool HasOwn(string directory) => FileNames.Any(name => File.Exists(Path.Combine(directory, name)));

    private static BitmapImage? TryLoad(string path) => Read(path, out var image) == LogoProblem.None ? image : null;

    private static LogoProblem Read(string path, out BitmapImage? image)
    {
        image = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0)
            {
                return LogoProblem.NotAnImage;
            }

            if (info.Length > MaxFileBytes)
            {
                return LogoProblem.TooLarge;
            }

            using var memory = new MemoryStream(File.ReadAllBytes(path));

            // The header tells the size; a small file can still unpack to a huge picture.
            var frame = BitmapDecoder.Create(memory, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth > MaxPixels || frame.PixelHeight > MaxPixels)
            {
                return LogoProblem.TooManyPixels;
            }

            memory.Position = 0;
            var loaded = new BitmapImage();
            loaded.BeginInit();
            loaded.CacheOption = BitmapCacheOption.OnLoad;
            loaded.StreamSource = memory;
            loaded.EndInit();
            loaded.Freeze();
            image = loaded;
            return LogoProblem.None;
        }
        // WIC reports damaged files as COMException (an ExternalException) or, for odd headers, OverflowException.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or ExternalException or OverflowException)
        {
            return LogoProblem.NotAnImage;
        }
    }
}
