using System.Globalization;
using System.Windows.Data;

namespace OdmpScore.Wpf.Views;

/// <summary>Shows a text in capitals (the small headings of the table and of the statistics), whatever the language file says.</summary>
[ValueConversion(typeof(string), typeof(string))]
public sealed class UpperCaseConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text ? text.ToUpper(culture) : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
