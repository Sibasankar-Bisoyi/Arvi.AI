using CommunityToolkit.Mvvm.ComponentModel;

namespace Arvi.Desktop.ViewModels;

public sealed partial class StreamingReply : ObservableObject
{
    [ObservableProperty] private string _content = "";
    [ObservableProperty] private string _status = "Thinking...";
}
