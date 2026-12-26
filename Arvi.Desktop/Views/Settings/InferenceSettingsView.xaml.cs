using System.Windows.Controls;

namespace Arvi.Desktop.Views;

public partial class InferenceSettingsView : UserControl
{
    public InferenceSettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => (DataContext as ViewModels.InferenceSettingsViewModel)?.SetActive(true);
        Unloaded += (_, _) => (DataContext as ViewModels.InferenceSettingsViewModel)?.SetActive(false);
    }
}
