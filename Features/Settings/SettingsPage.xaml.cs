using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using NtfyDesktop.Features.Rules.Ai;
using NtfyDesktop.Features.Settings.Dialogs;
using NtfyDesktop.Features.Updates;
using NtfyDesktop.Localization;
using Button = Wpf.Ui.Controls.Button;
using MessageBox = System.Windows.MessageBox;

namespace NtfyDesktop.Features.Settings;

public partial class SettingsPage : Page
{
    private readonly SettingsViewModel _vm;
    private bool _suspendKeySync;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _vm = viewModel;

        // Re-read settings every time the page is shown (page is transient, VM is a
        // singleton). Snapshot reset happens inside Load(), so IsDirty starts false.
        Loaded += (_, _) =>
        {
            _vm.Load();
            // PasswordBox.Password isn't bindable — push the loaded key in manually.
            _suspendKeySync = true;
            AiKeyBox.Password = _vm.AiApiKey;
            _suspendKeySync = false;
        };
    }

    private void OnAiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_suspendKeySync) return;
        _vm.AiApiKey = AiKeyBox.Password;
    }

    private static void ShowUnexpectedError(Exception ex) =>
        MessageBox.Show(Strings.Format("Error_Unexpected", ex.Message));

    private void OnManagePacksClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var vm = App.Services.GetRequiredService<Features.Rules.Editor.RulePackManagerViewModel>();
            var window = new Features.Rules.Editor.RulePackManagerWindow(vm) { Owner = Window.GetWindow(this) };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
        }
    }

    private async void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.SaveCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
        }
    }

    private void OnDiscardClicked(object sender, RoutedEventArgs e) => _vm.Load();

    // ===== Update channel (immediate action via confirm dialog) =====

    private async void OnSwitchChannelClicked(object sender, RoutedEventArgs e)
    {
        var target = _vm.TargetChannel;
        var targetName = target == UpdateChannels.Dev
            ? Strings.Get("Update_ChannelDev")
            : Strings.Get("Update_ChannelStable");

        // Opting into dev warns about stability; going to stable warns it may move you
        // to an earlier (downgrade) build, since the latest stable can trail the dev build.
        var content = target == UpdateChannels.Dev
            ? Strings.Get("Dialog_SwitchChannel_DevContent")
            : Strings.Get("Dialog_SwitchChannel_StableContent");

        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = Strings.Format("Dialog_SwitchChannel_Title", targetName),
            Content = content,
            PrimaryButtonText = Strings.Format("Dialog_SwitchChannel_Primary", targetName),
            CloseButtonText = Strings.Get("Common_Cancel"),
        };

        if (await dialog.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        try
        {
            await _vm.SetChannelAsync(target);
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
        }
    }

    // Cancel a pending switch — repoint back to the channel actually installed. No
    // confirm needed: it just stops the staged switch.
    private async void OnRevertChannelClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.SetChannelAsync(_vm.InstalledChannel);
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
        }
    }

    // ===== Server management (immediate-persist via dialog) =====

    private async void OnAddServerClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new ServerEditorDialog(existing: null) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            await _vm.AddOrUpdateServerAsync(dialog.Result, original: null);
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
        }
    }

    private async void OnEditServerClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ServerConfig server }) return;
        try
        {
            var dialog = new ServerEditorDialog(server) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            await _vm.AddOrUpdateServerAsync(dialog.Result, original: server);
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
        }
    }

    private async void OnRemoveServerClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ServerConfig server }) return;

        // There must always be at least one server (topics need somewhere to live,
        // new topics need a default).
        if (_vm.Servers.Count <= 1)
        {
            var info = new Wpf.Ui.Controls.MessageBox
            {
                Title = Strings.Get("Dialog_RemoveServer_Title"),
                Content = Strings.Get("Dialog_RemoveServer_LastOne"),
                CloseButtonText = Strings.Get("Common_OK"),
            };
            await info.ShowDialogAsync();
            return;
        }

        var topicCount = _vm.TopicCountForServer(server.Id);

        bool deleteHistory;

        if (topicCount > 0)
        {
            // Three-way: keep history, delete history, or cancel.
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = Strings.Get("Dialog_RemoveServer_Title"),
                Content = Strings.Format("Dialog_RemoveServer_WithTopics", server.DisplayLabel, topicCount),
                PrimaryButtonText = Strings.Get("Dialog_KeepHistory"),
                SecondaryButtonText = Strings.Get("Dialog_DeleteHistory"),
                CloseButtonText = Strings.Get("Common_Cancel"),
            };

            var result = await dialog.ShowDialogAsync();
            switch (result)
            {
                case Wpf.Ui.Controls.MessageBoxResult.Primary:   deleteHistory = false; break;
                case Wpf.Ui.Controls.MessageBoxResult.Secondary: deleteHistory = true;  break;
                default: return; // Cancel
            }
        }
        else
        {
            // No topics → no history to worry about.
            var confirm = new Wpf.Ui.Controls.MessageBox
            {
                Title = Strings.Get("Dialog_RemoveServer_Title"),
                Content = Strings.Format("Dialog_RemoveServer_Confirm", server.DisplayLabel),
                PrimaryButtonText = Strings.Get("Common_Remove"),
                CloseButtonText = Strings.Get("Common_Cancel"),
            };
            if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
            deleteHistory = false;
        }

        try
        {
            await _vm.RemoveServerAsync(server, deleteHistory);
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
        }
    }
}
