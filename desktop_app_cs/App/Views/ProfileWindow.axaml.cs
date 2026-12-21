using Avalonia.Controls;
using InfernoAnalyzer.App.ViewModels;

namespace InfernoAnalyzer.App.Views;

public partial class ProfileWindow : Window
{
    public ProfileWindow()
        : this(new MainWindowViewModel())
    {
    }

    public ProfileWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        DialogButtons.Arrange(Buttons);
        CloseButton.Click += (_, _) => Close();
    }
}
