using System.Windows;
using Arvi.Desktop.ViewModels;

namespace Arvi.Desktop;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}