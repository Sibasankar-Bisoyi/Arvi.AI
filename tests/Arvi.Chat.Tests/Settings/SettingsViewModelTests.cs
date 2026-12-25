using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;
using Arvi.Desktop.Services;
using Arvi.Desktop.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Settings;

[TestClass]
public sealed class SettingsViewModelTests
{
    [TestMethod]
    public void PreviewAndCategoryChangesDoNotCommitAndCancelRestoresPreferences()
    {
        var fixture = new EditorFixture();
        var editor = fixture.Editor;
        Assert.AreEqual(SettingsCategory.General, editor.SelectedCategory);
        Assert.IsFalse(editor.SaveSettingsCommand.CanExecute(null));

        editor.SelectedTheme = AppTheme.Light;
        editor.EnterToSend = false;
        editor.SelectCategoryCommand.Execute(SettingsCategory.Chat);

        Assert.AreEqual(SettingsCategory.Chat, editor.SelectedCategory);
        Assert.AreEqual(AppTheme.Light, fixture.Theme.Applied);
        Assert.AreEqual(AppTheme.Dark, fixture.Store.Current.Settings.Appearance.Theme);
        Assert.IsTrue(fixture.Store.Current.Settings.Chat.EnterToSend);
        Assert.IsTrue(editor.HasUnsavedChanges);
        Assert.IsTrue(editor.SaveSettingsCommand.CanExecute(null));
        editor.CancelChangesCommand.Execute(null);

        Assert.AreEqual(AppTheme.Dark, fixture.Theme.Applied);
        Assert.IsTrue(editor.EnterToSend);
        Assert.IsFalse(editor.HasUnsavedChanges);
        Assert.AreEqual(0, fixture.Store.Saves);
    }

    [TestMethod]
    public async Task FailedSavePreservesEditsAndSuccessfulSaveClearsModifiedState()
    {
        var fixture = new EditorFixture();
        fixture.Editor.AutoScroll = false;
        fixture.Store.FailSave = true;
        await fixture.Editor.SaveSettingsCommand.ExecuteAsync(null);

        Assert.AreEqual("Try saving again.", fixture.Editor.StatusMessage);
        Assert.IsTrue(fixture.Editor.HasUnsavedChanges);
        Assert.IsTrue(fixture.Store.Current.Settings.Chat.AutoScroll);

        fixture.Store.FailSave = false;
        await fixture.Editor.SaveSettingsCommand.ExecuteAsync(null);
        Assert.IsFalse(fixture.Editor.HasUnsavedChanges);
        Assert.IsFalse(fixture.Store.Current.Settings.Chat.AutoScroll);
    }

    [TestMethod]
    public async Task ResetOnlyStagesDefaultsAndNavigationSupportsStayDiscardAndSave()
    {
        var fixture = new EditorFixture();
        var editor = fixture.Editor;
        editor.SelectedTheme = AppTheme.Light;
        Assert.IsFalse(await editor.TryLeaveAsync());

        fixture.Dialogs.Leave = LeaveSettingsChoice.Save;
        fixture.Store.FailSave = true;
        Assert.IsFalse(await editor.TryLeaveAsync());
        Assert.IsTrue(editor.HasUnsavedChanges);

        fixture.Store.FailSave = false;
        Assert.IsTrue(await editor.TryLeaveAsync());
        fixture.Dialogs.Reset = true;
        editor.ResetToDefaultsCommand.Execute(null);
        Assert.AreEqual(AppTheme.Dark, fixture.Theme.Applied);
        Assert.AreEqual(AppTheme.Light, fixture.Store.Current.Settings.Appearance.Theme);
        Assert.IsTrue(editor.HasUnsavedChanges);

        fixture.Dialogs.Leave = LeaveSettingsChoice.Discard;
        Assert.IsTrue(await editor.TryLeaveAsync());
        Assert.AreEqual(AppTheme.Light, fixture.Theme.Applied);
        Assert.IsFalse(editor.HasUnsavedChanges);
        Assert.AreEqual(1, fixture.Store.Saves);
    }

    private sealed class EditorFixture
    {
        public TestSettingsService Store { get; } = new();
        public ThemeDouble Theme { get; } = new();
        public DialogDouble Dialogs { get; } = new();
        public SettingsViewModel Editor { get; }

        public EditorFixture() =>
            Editor = new SettingsViewModel(Store, new SettingsValidator(), Theme, Dialogs, new FolderDouble(), new PathDouble());
    }

    private sealed class ThemeDouble : IThemeService
    {
        public AppTheme Applied { get; private set; }

        public bool TryApply(AppTheme theme)
        {
            Applied = theme;
            return true;
        }
    }

    private sealed class DialogDouble : ISettingsDialogs
    {
        public LeaveSettingsChoice Leave { get; set; }
        public bool Reset { get; set; }
        public bool ConfirmReset() => Reset;
        public LeaveSettingsChoice ConfirmLeave() => Leave;
    }

    private sealed class FolderDouble : IDataFolderService { public bool TryOpen() => true; }
    private sealed class PathDouble : IApplicationPaths { public string DataDirectory => Path.GetTempPath(); }
}
