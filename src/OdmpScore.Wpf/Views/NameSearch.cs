using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace OdmpScore.Wpf.Views;

/// <summary>
/// Turns an editable <see cref="ComboBox"/> into a name search: while the user types, the drop-down lists only the known names that match
/// the text (any part, any case, umlauts as their base letter, every word of the text must occur), names that begin with it first.
/// Every field gets its own view of the names, so several fields narrow independently.
/// </summary>
public static class NameSearch
{
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth;

    public static readonly DependencyProperty NamesProperty =
        DependencyProperty.RegisterAttached("Names", typeof(IEnumerable<string>), typeof(NameSearch), new PropertyMetadata(null, OnNamesChanged));

    private static readonly DependencyProperty SearchProperty =
        DependencyProperty.RegisterAttached("Search", typeof(Search), typeof(NameSearch));

    public static IEnumerable<string>? GetNames(DependencyObject element) => (IEnumerable<string>?)element.GetValue(NamesProperty);

    public static void SetNames(DependencyObject element, IEnumerable<string>? value) => element.SetValue(NamesProperty, value);

    /// <summary>The names that match <paramref name="text"/>: those beginning with it first, each group in the order of <paramref name="names"/>.</summary>
    public static IReadOnlyList<string> Filter(IEnumerable<string> names, string? text)
    {
        var query = Query.Of(text);
        return [.. names.Where(query.Matches).OrderBy(query.Rank)];
    }

    private readonly record struct Query(string Text, string[] Words)
    {
        public static Query Of(string? text)
        {
            var trimmed = (text ?? string.Empty).Trim();
            return new Query(trimmed, trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        public bool IsEmpty => Words.Length == 0;

        public bool Matches(string name) => Words.All(w => Compare.IndexOf(name, w, Loose) >= 0);

        /// <summary>0 for a name that begins with the text, else 1 (<c>OrderBy</c> is stable).</summary>
        public int Rank(string name) => Compare.IsPrefix(name, Text, Loose) ? 0 : 1;
    }

    private static void OnNamesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox combo)
        {
            return;
        }

        if (combo.GetValue(SearchProperty) is not Search search)
        {
            search = new Search(combo);
            combo.SetValue(SearchProperty, search);
        }

        search.Replace((IEnumerable<string>?)e.NewValue ?? []);
    }

    private sealed class Search
    {
        private readonly ComboBox _combo;
        private ListCollectionView _view = new(Array.Empty<string>());
        private Query _query = Query.Of(null);
        private bool _busy;

        public Search(ComboBox combo)
        {
            _combo = combo;
            combo.IsTextSearchEnabled = false; // no auto-completion: the list does the suggesting
            combo.IsSynchronizedWithCurrentItem = false; // an own view starts at its first item, which must not fill in a name
            combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnTextChanged));
        }

        public void Replace(IEnumerable<string> names)
        {
            var list = names.ToList();
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < list.Count; i++)
            {
                order.TryAdd(list[i], i);
            }

            var text = _combo.Text;
            _busy = true;
            try
            {
                _view = new ListCollectionView(list) { CustomSort = new RankComparer(this, order) };
                Narrow(text);
                _combo.ItemsSource = _view;
                RestoreText(text);
            }
            finally
            {
                _busy = false;
            }
        }

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_busy || e.OriginalSource is not TextBox box)
            {
                return;
            }

            var text = box.Text;
            if (_combo.SelectedItem is string chosen && string.Equals(chosen, text, StringComparison.Ordinal))
            {
                return; // the text comes from picking an entry of the list
            }

            _busy = true;
            try
            {
                Narrow(text);
                RestoreText(text);
                // Only the user's typing opens the list, not a name that the program fills in.
                var open = _combo.IsKeyboardFocusWithin && !_query.IsEmpty && _view.Count > 0;
                if (open != _combo.IsDropDownOpen)
                {
                    _combo.IsDropDownOpen = open;
                }

                if (open)
                {
                    RestoreText(text);
                }
            }
            finally
            {
                _busy = false;
            }
        }

        private void Narrow(string text)
        {
            _query = Query.Of(text);
            _view.Filter = _query.IsEmpty ? null : o => o is string s && _query.Matches(s);
            _view.Refresh();
        }

        /// <summary>Changing the list or opening it may clear or select the text of the field: put it back, caret at the end.</summary>
        private void RestoreText(string text)
        {
            if (_combo.Template?.FindName("PART_EditableTextBox", _combo) is not TextBox box)
            {
                return;
            }

            if (box.Text != text)
            {
                box.Text = text;
            }

            if (box.IsKeyboardFocused && box.SelectionLength > 0 && box.SelectionLength == box.Text.Length)
            {
                box.Select(box.Text.Length, 0);
            }
        }

        private sealed class RankComparer(Search owner, Dictionary<string, int> order) : IComparer
        {
            public int Compare(object? x, object? y)
            {
                var a = x as string ?? string.Empty;
                var b = y as string ?? string.Empty;
                var byRank = owner._query.Rank(a).CompareTo(owner._query.Rank(b));
                return byRank != 0 ? byRank : order.GetValueOrDefault(a).CompareTo(order.GetValueOrDefault(b));
            }
        }
    }
}
