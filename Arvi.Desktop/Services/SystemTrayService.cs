using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Arvi.Desktop.Services;

public sealed class SystemTrayService : IDisposable
{
    private Forms.NotifyIcon? _tray;
    private Forms.ContextMenuStrip? _menu;
    private Icon? _icon;

    public bool Start(Action open, Action chat, Action settings, Action exit)
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("/Arvi.Desktop;component/Assets/Icons/Arvi.ico", UriKind.Relative));
            if (resource is null)
                return false;
            using (resource.Stream)
                _icon = new Icon(resource.Stream, Forms.SystemInformation.SmallIconSize);

            _menu = new Forms.ContextMenuStrip();
            _menu.Items.Add(new Forms.ToolStripLabel("Arvi.AI"));
            _menu.Items.Add(new Forms.ToolStripSeparator());
            _menu.Items.Add("Open Arvi.AI", null, (_, _) => open());
            _menu.Items.Add("New Chat", null, (_, _) => chat());
            _menu.Items.Add("Settings", null, (_, _) => settings());
            _menu.Items.Add(new Forms.ToolStripSeparator());
            _menu.Items.Add("Exit Arvi.AI", null, (_, _) => exit());

            _tray = new Forms.NotifyIcon { Icon = _icon, Text = "Arvi.AI — Personal AI Assistant", ContextMenuStrip = _menu };
            _tray.MouseDoubleClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
            _tray.Visible = true;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or
            System.IO.IOException or NotSupportedException or System.Windows.Markup.XamlParseException or
            System.Runtime.InteropServices.ExternalException)
        {
            Dispose();
            return false;
        }
    }

    public void Dispose()
    {
        _tray?.Dispose();
        _tray = null;
        _menu?.Dispose();
        _menu = null;
        _icon?.Dispose();
        _icon = null;
    }
}
