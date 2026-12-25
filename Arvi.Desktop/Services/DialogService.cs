using Arvi.Desktop.Views;

namespace Arvi.Desktop.Services;

public interface IChatDialogs
{
    string? RequestTitle(string currentTitle);
    bool ConfirmDelete(string title);
}

public enum LeaveSettingsChoice { Stay, Save, Discard }

public interface ISettingsDialogs
{
    bool ConfirmReset();
    LeaveSettingsChoice ConfirmLeave();
}

public sealed class DialogService : IChatDialogs, ISettingsDialogs
{
    public string? RequestTitle(string currentTitle)
    {
        var dialog = new RenameConversationDialog(currentTitle)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        return dialog.ShowDialog() == true ? dialog.TitleText : null;
    }

    public bool ConfirmDelete(string title) =>
        Choose("Delete conversation", $"Delete “{title}” and its messages?", "Yes", "No") == 1;

    public bool ConfirmReset() =>
        Choose("Reset to defaults", "Replace your edits with default preferences? Save Changes to keep the defaults.",
               "Reset", "Cancel") == 1;

    public LeaveSettingsChoice ConfirmLeave() =>
        (LeaveSettingsChoice)Choose("Unsaved settings", "Save your settings changes before leaving?",
                                    "Save", "Stay", "Discard");

    private static int Choose(string title, string message, string primary, string cancel, string? secondary = null)
    {
        var dialog = new ChoiceDialog(title, message, primary, cancel, secondary)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        dialog.ShowDialog();
        return dialog.Choice;
    }
}
