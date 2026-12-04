using System.Windows;
using System.Windows.Controls;

namespace OdmpScore.Wpf.Views;

/// <summary>Limits the text of an editable <see cref="ComboBox"/> (WPF has no property for it; the limit goes on the text box inside).</summary>
public static class EditableComboLimit
{
    public static readonly DependencyProperty MaxLengthProperty =
        DependencyProperty.RegisterAttached("MaxLength", typeof(int), typeof(EditableComboLimit), new PropertyMetadata(0, OnChanged));

    public static int GetMaxLength(DependencyObject element) => (int)element.GetValue(MaxLengthProperty);

    public static void SetMaxLength(DependencyObject element, int value) => element.SetValue(MaxLengthProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox combo)
        {
            return;
        }

        combo.Loaded -= OnLoaded;
        combo.Loaded += OnLoaded;
        Apply(combo);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Apply((ComboBox)sender);

    private static void Apply(ComboBox combo)
    {
        combo.ApplyTemplate();
        if (combo.Template?.FindName("PART_EditableTextBox", combo) is TextBox box)
        {
            box.MaxLength = GetMaxLength(combo);
        }
    }
}
