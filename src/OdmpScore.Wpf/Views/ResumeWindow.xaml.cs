using System.Windows;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Views;

/// <summary>The question about a match that was found at start. It closes when the question is answered.</summary>
public partial class ResumeWindow : Window
{
    public ResumeWindow(ResumeViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Answered += (_, _) => Close();
    }
}
