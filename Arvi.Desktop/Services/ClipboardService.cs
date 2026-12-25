using System.Runtime.InteropServices;
using System.Windows;

namespace Arvi.Desktop.Services;

public interface IChatClipboard
{
    bool TryCopy(string content);
}

public sealed class ClipboardService : IChatClipboard
{
    public bool TryCopy(string content)
    {
        try
        {
            Clipboard.SetText(content);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }
}
