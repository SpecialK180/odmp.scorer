using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;
using OdmpScore.Wpf.Themes;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>A scheme to start from.</summary>
public sealed record BaseOption(ThemeChoice Value, string Label);

/// <summary>One colour of the scheme in the editor.</summary>
public sealed class ColorEntry : ObservableObject
{
    private Color _color;
    private bool _isModified;

    public ColorEntry(string name, Color color)
    {
        Name = name;
        _color = color;
    }

    /// <summary>The name of the colour (<see cref="ThemeColors.Names"/>).</summary>
    public string Name { get; }

    public string Label => Strings.Get("ThemeColor." + Name);

    public Color Color
    {
        get => _color;
        set
        {
            if (SetProperty(ref _color, value))
            {
                OnPropertyChanged(nameof(Brush));
                OnPropertyChanged(nameof(Hex));
            }
        }
    }

    public Brush Brush => new SolidColorBrush(_color);

    public string Hex => ThemeColors.ToHex(_color);

    /// <summary>Whether the colour differs from the scheme it starts from.</summary>
    public bool IsModified
    {
        get => _isModified;
        set => SetProperty(ref _isModified, value);
    }
}

/// <summary>
/// The editor of the own colours: a scheme to start from, and every colour of it that can be changed. Every change is reported at once
/// (<see cref="Changed"/>) so the program can show it live.
/// </summary>
public sealed class ColorEditorViewModel : ObservableObject
{
    /// <summary>The schemes a custom scheme can start from.</summary>
    public static IReadOnlyList<ThemeChoice> BaseChoices { get; } =
        [ThemeChoice.Light, ThemeChoice.Dark, ThemeChoice.BlueNight, ThemeChoice.Green, ThemeChoice.Sepia, ThemeChoice.HighContrast];

    /// <summary>The schemes with their names, for a list to choose from.</summary>
    public IReadOnlyList<BaseOption> BaseOptionList { get; } = [.. BaseChoices.Select(c => new BaseOption(c, Strings.Get("Theme." + c)))];

    private static readonly JsonSerializerOptions FileOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly Func<ThemeChoice, IReadOnlyDictionary<string, Color>> _palette;
    private ThemeChoice _base;
    private IReadOnlyDictionary<string, Color> _basePalette;
    private ColorEntry? _selected;
    private string _hexText = string.Empty;
    private bool _updating;
    private bool _bulk;

    /// <param name="palette">The colours of a built-in scheme.</param>
    /// <param name="colorBase">The scheme to start from.</param>
    /// <param name="colors">The colours already changed (name → <c>#RRGGBB</c>).</param>
    public ColorEditorViewModel(Func<ThemeChoice, IReadOnlyDictionary<string, Color>> palette, ThemeChoice colorBase, IReadOnlyDictionary<string, string>? colors)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        _base = BaseChoices.Contains(colorBase) ? colorBase : ThemeChoice.Light;
        _basePalette = palette(_base);
        foreach (var name in ThemeColors.Names)
        {
            var entry = new ColorEntry(name, _basePalette[name]);
            if (colors is not null && colors.TryGetValue(name, out var hex) && ThemeColors.TryParse(hex, out var color))
            {
                entry.Color = color;
            }

            entry.IsModified = entry.Color != _basePalette[name];
            entry.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ColorEntry.Color))
                {
                    entry.IsModified = entry.Color != _basePalette[entry.Name];
                    Notify();
                }
            };
            Entries.Add(entry);
        }

        ResetSelectedCommand = new RelayCommand(ResetSelected);
        ResetAllCommand = new RelayCommand(ResetAll);
        Selected = Entries[0];
    }

    public ObservableCollection<ColorEntry> Entries { get; } = [];

    /// <summary>Raised after every change, with the scheme and the colours that differ from it.</summary>
    public event Action<ThemeChoice, IReadOnlyDictionary<string, string>>? Changed;

    public IRelayCommand ResetSelectedCommand { get; }

    public IRelayCommand ResetAllCommand { get; }

    public ThemeChoice Base
    {
        get => _base;
        set
        {
            if (value == _base || !BaseChoices.Contains(value))
            {
                return;
            }

            // The colours changed by hand stay; the others follow the new scheme.
            var kept = Overrides();
            _base = value;
            _basePalette = _palette(value);
            _bulk = true;
            foreach (var entry in Entries)
            {
                entry.Color = kept.TryGetValue(entry.Name, out var hex) && ThemeColors.TryParse(hex, out var c) ? c : _basePalette[entry.Name];
                entry.IsModified = entry.Color != _basePalette[entry.Name];
            }

            _bulk = false;
            OnPropertyChanged();
            Refresh();
            Notify();
        }
    }

    public ColorEntry? Selected
    {
        get => _selected;
        set
        {
            SetProperty(ref _selected, value);
            Refresh();
        }
    }

    /// <summary>The colour of the selected entry as text, <c>#RRGGBB</c>; a valid text is taken over while typing.</summary>
    public string HexText
    {
        get => _hexText;
        set
        {
            if (SetProperty(ref _hexText, value) && !_updating && Selected is not null && ThemeColors.TryParse(value, out var color))
            {
                Selected.Color = color;
                Refresh(keepText: true);
            }
        }
    }

    public bool HexIsValid => ThemeColors.TryParse(_hexText, out _);

    public byte Red
    {
        get => Selected?.Color.R ?? 0;
        set => Set(c => Color.FromRgb(value, c.G, c.B));
    }

    public byte Green
    {
        get => Selected?.Color.G ?? 0;
        set => Set(c => Color.FromRgb(c.R, value, c.B));
    }

    public byte Blue
    {
        get => Selected?.Color.B ?? 0;
        set => Set(c => Color.FromRgb(c.R, c.G, value));
    }

    /// <summary>A hint when text and background are hard to tell apart, else empty.</summary>
    public string Warning
    {
        get
        {
            var colors = Entries.ToDictionary(e => e.Name, e => e.Color);
            var low = ThemeColors.LowContrast(colors);
            return low.Count == 0
                ? string.Empty
                : Strings.Format("ColorEditor.LowContrast", string.Join(", ", low.Select(p => $"{Strings.Get("ThemeColor." + p.Text)} / {Strings.Get("ThemeColor." + p.Background)}")));
        }
    }

    /// <summary>The colours that differ from the scheme (name → <c>#RRGGBB</c>).</summary>
    public IReadOnlyDictionary<string, string> Overrides() =>
        Entries.Where(e => e.Color != _basePalette[e.Name]).ToDictionary(e => e.Name, e => e.Hex, StringComparer.Ordinal);

    /// <summary>The scheme as a file the operator can pass on.</summary>
    public string Export() => JsonSerializer.Serialize(
        new ColorFile(Base.ToString(), Entries.ToDictionary(e => e.Name, e => e.Hex, StringComparer.Ordinal)),
        FileOptions);

    /// <summary>Takes a scheme from a file written by <see cref="Export"/>.</summary>
    /// <returns><c>false</c> if the text is not such a file.</returns>
    public bool TryImport(string json)
    {
        try
        {
            var file = JsonSerializer.Deserialize<ColorFile>(json, FileOptions);
            if (file?.Colors is null || file.Colors.Count == 0)
            {
                return false;
            }

            var colorBase = Enum.TryParse<ThemeChoice>(file.Base, true, out var parsed) && BaseChoices.Contains(parsed) ? parsed : ThemeChoice.Light;
            var read = new Dictionary<string, Color>();
            foreach (var (name, hex) in file.Colors)
            {
                if (ThemeColors.Names.Contains(name) && ThemeColors.TryParse(hex, out var color))
                {
                    read[name] = color;
                }
            }

            if (read.Count == 0)
            {
                return false;
            }

            Base = colorBase;
            _bulk = true;
            foreach (var entry in Entries)
            {
                entry.Color = read.TryGetValue(entry.Name, out var c) ? c : _basePalette[entry.Name];
            }

            _bulk = false;
            Refresh();
            Notify();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record ColorFile(string? Base, Dictionary<string, string>? Colors);

    private void ResetSelected()
    {
        if (Selected is not null)
        {
            Selected.Color = _basePalette[Selected.Name];
            Refresh();
        }
    }

    private void ResetAll()
    {
        _bulk = true;
        foreach (var entry in Entries)
        {
            entry.Color = _basePalette[entry.Name];
        }

        _bulk = false;
        Refresh();
        Notify();
    }

    private void Set(Func<Color, Color> change)
    {
        if (Selected is not null)
        {
            Selected.Color = change(Selected.Color);
            Refresh();
        }
    }

    private void Notify()
    {
        if (_bulk)
        {
            return;
        }

        OnPropertyChanged(nameof(Warning));
        Changed?.Invoke(_base, Overrides());
    }

    private void Refresh(bool keepText = false)
    {
        _updating = true;
        if (!keepText)
        {
            _hexText = Selected?.Hex ?? string.Empty;
            OnPropertyChanged(nameof(HexText));
        }

        OnPropertyChanged(nameof(HexIsValid));
        OnPropertyChanged(nameof(Red));
        OnPropertyChanged(nameof(Green));
        OnPropertyChanged(nameof(Blue));
        OnPropertyChanged(nameof(Selected));
        _updating = false;
    }
}
