using System.Windows;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>The small window in which the figures of the statistics are ticked; every tick counts at once in the main window.</summary>
public partial class StatisticsWindow : Window
{
    public StatisticsWindow(MainViewModel main)
    {
        ArgumentNullException.ThrowIfNull(main);
        InitializeComponent();
        DataContext = main;
    }
}
