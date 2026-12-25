using CommunityToolkit.Mvvm.ComponentModel;

namespace Arvi.Desktop.ViewModels
{
    public partial class MainViewModel : BaseViewModel
    {
        [ObservableProperty]
        private string _title = "Arvi.AI";
    }
}
