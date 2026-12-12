using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

/// <summary>The optional logo: loaded from a folder, shown in a strip at the very bottom of the main window.</summary>
public sealed class LogoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("The logo test failed.", failure);
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));

    private string Folder(string name)
    {
        var folder = Path.Combine(_dir, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    // A small PNG of the given size (written in an STA thread).
    private static void WritePng(string path, int width, int height)
    {
        Sta(() =>
        {
            var pixels = new byte[width * height * 4];
            Array.Fill(pixels, (byte)200);
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        });
    }

    private static int? LoadedWidth(params string[] folders)
    {
        int? width = null;
        Sta(() => width = LogoLoader.Load(folders)?.Width is { } w ? (int)w : null);
        return width;
    }

    [Fact]
    public void Load_returns_the_png_of_the_first_folder_that_has_one()
    {
        var first = Folder("first");
        var second = Folder("second");
        WritePng(Path.Combine(first, "logo.png"), 40, 10);
        WritePng(Path.Combine(second, "logo.png"), 80, 20);

        Assert.Equal(40, LoadedWidth(first, second));
    }

    [Fact]
    public void Load_falls_back_to_the_second_folder()
    {
        var first = Folder("first");
        var second = Folder("second");
        WritePng(Path.Combine(second, "logo.png"), 80, 20);

        Assert.Equal(80, LoadedWidth(first, second));
    }

    [Fact]
    public void Load_returns_null_without_a_file()
    {
        Assert.Null(LoadedWidth(Folder("first"), Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void Load_returns_null_for_an_empty_file()
    {
        var folder = Folder("first");
        File.WriteAllBytes(Path.Combine(folder, "logo.png"), []);

        Assert.Null(LoadedWidth(folder));
    }

    [Fact]
    public void Load_returns_null_for_a_file_that_is_not_an_image()
    {
        var folder = Folder("first");
        File.WriteAllText(Path.Combine(folder, "logo.png"), "this is not a picture");

        Assert.Null(LoadedWidth(folder));
    }

    [Fact]
    public void Load_returns_null_for_a_truncated_png()
    {
        var folder = Folder("first");
        var path = Path.Combine(folder, "logo.png");
        WritePng(path, 40, 10);
        var whole = File.ReadAllBytes(path);
        File.WriteAllBytes(path, whole[..60]);

        Assert.Null(LoadedWidth(folder));
    }

    [Fact]
    public void Load_continues_with_the_next_candidate_when_the_first_is_invalid()
    {
        var first = Folder("first");
        var second = Folder("second");
        File.WriteAllText(Path.Combine(first, "logo.png"), "this is not a picture");
        WritePng(Path.Combine(second, "logo.png"), 80, 20);

        Assert.Equal(80, LoadedWidth(first, second));
    }

    [Fact]
    public void Load_continues_with_the_jpg_when_the_png_of_the_same_folder_is_invalid()
    {
        var folder = Folder("first");
        File.WriteAllText(Path.Combine(folder, "logo.png"), "this is not a picture");
        Sta(() =>
        {
            var pixels = new byte[20 * 10 * 4];
            var bitmap = BitmapSource.Create(20, 10, 96, 96, PixelFormats.Bgra32, null, pixels, 20 * 4);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(folder, "logo.jpg"));
            encoder.Save(stream);
        });

        Assert.Equal(20, LoadedWidth(folder));
    }

    [Fact]
    public void Load_returns_null_for_a_file_over_1_MB()
    {
        var folder = Folder("first");
        var path = Path.Combine(folder, "logo.png");
        WritePng(path, 40, 10);
        using (var stream = new FileStream(path, FileMode.Append))
        {
            stream.Write(new byte[(int)LogoLoader.MaxFileBytes]);
        }

        Assert.Null(LoadedWidth(folder));
    }

    [Fact]
    public void Load_returns_null_for_an_image_over_2048_pixels()
    {
        var folder = Folder("first");
        WritePng(Path.Combine(folder, "logo.png"), LogoLoader.MaxPixels + 1, 4);

        Assert.Null(LoadedWidth(folder));
    }

    [Fact]
    public void Load_returns_null_when_logo_png_is_a_directory()
    {
        var folder = Folder("first");
        Directory.CreateDirectory(Path.Combine(folder, "logo.png"));

        Assert.Null(LoadedWidth(folder));
    }

    [Fact]
    public void Load_tries_the_jpg_when_there_is_no_png()
    {
        var folder = Folder("first");
        Sta(() =>
        {
            var pixels = new byte[20 * 10 * 4];
            var bitmap = BitmapSource.Create(20, 10, 96, 96, PixelFormats.Bgra32, null, pixels, 20 * 4);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(folder, "logo.jpg"));
            encoder.Save(stream);
        });

        Assert.Equal(20, LoadedWidth(folder));
    }

    [Fact]
    public void Import_copies_the_picture_as_logo_png()
    {
        var source = Path.Combine(Folder("elsewhere"), "my picture.png");
        WritePng(source, 40, 10);
        var target = Path.Combine(_dir, "logo");

        Assert.Equal(LogoProblem.None, LogoLoader.Import(source, target));

        Assert.True(File.Exists(Path.Combine(target, "logo.png")));
        Assert.True(File.Exists(source));
        Assert.Equal(40, LoadedWidth(target));
    }

    [Fact]
    public void Import_of_a_jpg_replaces_an_old_png()
    {
        var target = Folder("logo");
        WritePng(Path.Combine(target, "logo.png"), 40, 10);
        var source = Path.Combine(Folder("elsewhere"), "new.jpg");
        Sta(() =>
        {
            var bitmap = BitmapSource.Create(20, 10, 96, 96, PixelFormats.Bgra32, null, new byte[20 * 10 * 4], 20 * 4);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(source);
            encoder.Save(stream);
        });

        Assert.Equal(LogoProblem.None, LogoLoader.Import(source, target));

        Assert.False(File.Exists(Path.Combine(target, "logo.png")));
        Assert.Equal(20, LoadedWidth(target));
    }

    [Fact]
    public void Import_refuses_what_Load_would_refuse_and_keeps_the_old_logo()
    {
        var target = Folder("logo");
        WritePng(Path.Combine(target, "logo.png"), 40, 10);
        var elsewhere = Folder("elsewhere");
        var huge = Path.Combine(elsewhere, "huge.png");
        WritePng(huge, LogoLoader.MaxPixels + 1, 4);
        var text = Path.Combine(elsewhere, "text.png");
        File.WriteAllText(text, "not a picture");
        var gif = Path.Combine(elsewhere, "x.gif");
        WritePng(gif, 4, 4);

        Assert.Equal(LogoProblem.TooManyPixels, LogoLoader.Import(huge, target));
        Assert.Equal(LogoProblem.NotAnImage, LogoLoader.Import(text, target));
        Assert.Equal(LogoProblem.NotAnImage, LogoLoader.Import(gif, target));
        Assert.Equal(40, LoadedWidth(target));
    }

    [Fact]
    public void Remove_deletes_the_own_logo()
    {
        var target = Folder("logo");
        WritePng(Path.Combine(target, "logo.png"), 40, 10);
        Assert.True(LogoLoader.HasOwn(target));

        Assert.True(LogoLoader.Remove(target));

        Assert.False(LogoLoader.HasOwn(target));
        Assert.Null(LoadedWidth(target));
    }

    [Fact]
    public void Folders_are_the_logo_directory_of_the_settings_then_the_one_next_to_the_program()
    {
        var paths = new StoragePaths(_dir);

        Assert.Equal<string>([Path.Combine(_dir, "logo"), Path.Combine(AppContext.BaseDirectory, "logo")], [.. LogoLoader.Folders(paths)]);
        Assert.Equal(Path.Combine(_dir, "logo"), paths.LogoDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_logo_is_a_frozen_drawing_with_the_extent_of_the_svg(bool dark)
    {
        Sta(() =>
        {
            var logo = DefaultLogo.Create(dark);

            Assert.True(logo.IsFrozen);
            Assert.Equal(260, logo.Width);
            Assert.Equal(64, logo.Height);
        });
    }

    private MatchViewModel NewMatch(int sides)
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        var people = Enumerable.Range(1, sides).Select(i => Side.Human("Player " + i).Value!).ToArray();
        var rules = GameRules.FromFirstTo(1, startScore: 40).Value!;
        var vm = new MatchViewModel(services, MatchSession.Create(rules, people, true, services.Clock, services.Ids).Value!, new MatchMetadata());
        _disposables.Add(vm);
        vm.Start(0);
        return vm;
    }

    [Fact]
    public void ShowLogo_follows_the_logo()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var changed = new List<string?>();
            ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            Assert.False(vm.ShowLogo);

            var picture = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
            vm.Logo = picture;

            Assert.True(vm.ShowLogo);
            Assert.Same(picture, vm.Logo);
            Assert.Contains(nameof(MainViewModel.ShowLogo), changed);

            changed.Clear();
            vm.Logo = null;

            Assert.False(vm.ShowLogo);
            Assert.Contains(nameof(MainViewModel.ShowLogo), changed);
        });
    }

    [Fact]
    public void ShowLogo_stays_true_with_a_match_of_three_sides()
    {
        Sta(() =>
        {
            var vm = new MainViewModel
            {
                Logo = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8),
            };

            vm.SetMatch(NewMatch(3));

            Assert.True(vm.HasThreePlayers);
            Assert.True(vm.ShowLogo);

            vm.SetMatch(null);
            Assert.True(vm.ShowLogo);
        });
    }

    [Fact]
    public void Logo_sits_at_the_right_of_the_key_bar_and_is_visible_only_with_a_logo()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow(vm);
            Pump();
            window.Measure(new Size(1280, 720));
            window.Arrange(new Rect(0, 0, 1280, 720));
            window.UpdateLayout();
            var logo = (Image)window.FindName("LogoImage");

            Assert.Equal(Visibility.Collapsed, logo.Visibility);

            vm.Logo = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
            Pump();
            window.UpdateLayout();

            Assert.Equal(Visibility.Visible, logo.Visibility);

            var bar = (DockPanel)logo.Parent;
            Assert.Equal(Dock.Right, DockPanel.GetDock(logo));
            Assert.Same(window.FindName("FooterZone"), ((FrameworkElement)bar).Parent);
            Assert.Same(window.FindName("FunctionKeyBar"), bar.Children[1]);
        });
    }
}
