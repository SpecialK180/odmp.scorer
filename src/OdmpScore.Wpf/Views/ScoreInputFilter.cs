using System.Windows;
using System.Windows.Controls;

namespace OdmpScore.Wpf.Views;

/// <summary>
/// Lets a text field take only what a visit is written with: digits, <c>T</c>, <c>D</c> (any case) and <c>+</c>. Typing and pasting
/// both go through it, so nothing else gets into the field.
/// </summary>
public static class ScoreInputFilter
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(ScoreInputFilter), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Whether every character of the text may be typed.</summary>
    public static bool IsAllowed(string? text) => text is not null && text.All(IsAllowed);

    /// <summary>The text without the characters that may not be typed.</summary>
    public static string Clean(string text) => new([.. text.Where(IsAllowed)]);

    private static bool IsAllowed(char c) => c is >= '0' and <= '9' or 'T' or 't' or 'D' or 'd' or '+';

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        if (e.NewValue is true)
        {
            box.PreviewTextInput += OnTextInput;
            DataObject.AddPastingHandler(box, OnPaste);
        }
        else
        {
            box.PreviewTextInput -= OnTextInput;
            DataObject.RemovePastingHandler(box, OnPaste);
        }
    }

    private static void OnTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e) => e.Handled = !IsAllowed(e.Text);

    private static void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetDataPresent(DataFormats.UnicodeText) && e.DataObject.GetData(DataFormats.UnicodeText) is string text)
        {
            if (IsAllowed(text))
            {
                return;
            }

            // Pasted text keeps only what may be typed.
            var cleaned = new DataObject();
            cleaned.SetData(DataFormats.UnicodeText, Clean(text));
            e.DataObject = cleaned;
        }
        else
        {
            e.CancelCommand();
        }
    }
}
