using System.Windows;
using AcqCore.App.ViewModels;

namespace AcqCore.App;

public partial class MainWindow : Window
{
    public MainWindow(ShellViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
