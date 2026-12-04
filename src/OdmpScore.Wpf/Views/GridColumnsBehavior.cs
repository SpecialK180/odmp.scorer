using System.Windows;
using System.Windows.Controls;
using OdmpScore.Wpf.Layout;

namespace OdmpScore.Wpf.Views;

/// <summary>
/// Applies a <see cref="LayoutPlan"/> to a <see cref="Grid"/> with three columns (left statistics, score table, right statistics):
/// the star weights of the plan, 0 for a hidden zone. This is all the window does with the numbers; they come from the view model.
/// </summary>
public static class GridColumnsBehavior
{
    public static readonly DependencyProperty PlanProperty = DependencyProperty.RegisterAttached(
        "Plan",
        typeof(LayoutPlan),
        typeof(GridColumnsBehavior),
        new PropertyMetadata(null, OnPlanChanged));

    public static LayoutPlan? GetPlan(DependencyObject element) => (LayoutPlan?)element.GetValue(PlanProperty);

    public static void SetPlan(DependencyObject element, LayoutPlan? value) => element.SetValue(PlanProperty, value);

    private static void OnPlanChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Grid grid || e.NewValue is not LayoutPlan plan)
        {
            return;
        }

        if (grid.ColumnDefinitions.Count != 3)
        {
            grid.ColumnDefinitions.Clear();
            for (var i = 0; i < 3; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
            }
        }

        grid.ColumnDefinitions[0].Width = Width(plan.LeftWeight);
        grid.ColumnDefinitions[1].Width = Width(plan.TableWeight);
        grid.ColumnDefinitions[2].Width = Width(plan.RightWeight);
    }

    private static GridLength Width(double weight) => weight > 0 ? new GridLength(weight, GridUnitType.Star) : new GridLength(0);
}
