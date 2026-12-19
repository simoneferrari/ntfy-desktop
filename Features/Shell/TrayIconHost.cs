using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using H.NotifyIcon;
using NtfyDesktop.Features.Connections;
using NtfyDesktop.Features.Notifications;
using NtfyDesktop.Localization;

namespace NtfyDesktop.Features.Shell;

// Owns the system-tray icon: the app's bell glyph on a background coloured by
// connection status (green / amber / red), so health reads at a glance without
// opening the window. Pause is independent — it doesn't change the icon (sockets
// aren't unhealthy when paused); it only flips the menu item label and tooltip.
internal sealed class TrayIconHost : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly ContextMenu _menu = new();
    private readonly MenuItem _showItem = new();
    private readonly MenuItem _pauseItem = new();
    private readonly MenuItem _disconnectItem = new();
    private readonly MenuItem _reconnectItem = new();
    private readonly MenuItem? _checkUpdatesItem;
    private readonly MenuItem _quitItem = new();

    // The icon currently handed to the tray. H.NotifyIcon disposes the icon it's
    // given when a new one replaces it, so we hand it a *fresh* icon each render
    // and dispose the previous one ourselves — never reuse an instance.
    private System.Drawing.Icon? _activeIcon;

    private ConnectionStatus _lastConnection = ConnectionStatus.Disconnected;
    private NotificationStatus _lastNotifications = NotificationStatus.Active;
    private int _lastUnread;

    public TrayIconHost(App app)
    {
        _showItem.Command = new RelayCommand(app.ShowMainWindow);
        _pauseItem.Command = new RelayCommand(app.TogglePause);
        _disconnectItem.Command = new RelayCommand(app.DisconnectAllConnections);
        _reconnectItem.Command = new RelayCommand(app.ReconnectAllConnections);
        _quitItem.Command = new RelayCommand(app.QuitApp);

        _menu.Items.Add(_showItem);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(_disconnectItem);
        _menu.Items.Add(_reconnectItem);

        // Manual update check — only when auto-update is operative (a Velopack install).
        if (app.UpdatesSupported)
        {
            _checkUpdatesItem = new MenuItem { Command = new RelayCommand(app.CheckForUpdates) };
            _menu.Items.Add(new Separator());
            _menu.Items.Add(_checkUpdatesItem);
        }

        _menu.Items.Add(new Separator());
        _menu.Items.Add(_quitItem);

        _icon = new TaskbarIcon
        {
            ToolTipText = App.NAME,
            ContextMenu = _menu,
            LeftClickCommand = new RelayCommand(app.ShowMainWindow),
            NoLeftClickDelay = true,
        };

        ApplyLanguage();
        Render();
        _icon.ForceCreate();
        Strings.Current.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // Update the existing menu items in place. Assigning a newly built ContextMenu (or
        // reusing _pauseItem in one) throws "Element already has a logical parent".
        ApplyLanguage();
        Render();
    }

    private void ApplyLanguage()
    {
        _showItem.Header = Strings.Get("Tray_Show");
        _disconnectItem.Header = Strings.Get("Connections_DisconnectAll");
        _reconnectItem.Header = Strings.Get("Connections_ReconnectAll");
        _quitItem.Header = Strings.Get("Tray_Quit");
        if (_checkUpdatesItem is not null)
            _checkUpdatesItem.Header = Strings.Get("Tray_CheckForUpdates");
        _pauseItem.Header = _lastNotifications == NotificationStatus.Paused
            ? Strings.Get("Main_ResumeNotifications")
            : Strings.Get("Main_PauseNotifications");
    }

    public void SetConnectionStatus(ConnectionStatus status)
    {
        if (status == _lastConnection) return; // avoid reloading the icon on no-op updates
        _lastConnection = status;
        Render();
    }

    public void SetNotificationStatus(NotificationStatus status)
    {
        if (status == _lastNotifications) return; // avoid reloading the icon on no-op updates
        _lastNotifications = status;
        Render();
    }

    public void SetUnreadCount(int count)
    {
        if (count == _lastUnread) return; // avoid rebuilding the icon on no-op updates
        _lastUnread = count;
        Render();
    }

    private void Render()
    {
        var (file, connectionWord) = _lastConnection switch
        {
            ConnectionStatus.Connected    => ("tray-connected.ico",    Strings.Get("Tray_Connected")),
            ConnectionStatus.Degraded     => ("tray-degraded.ico",     Strings.Get("Tray_Reconnecting")),
            ConnectionStatus.Disconnected => ("tray-disconnected.ico", Strings.Get("Tray_Disconnected")),
            _                             => ("tray-disconnected.ico", Strings.Get("Status_Dash")),
        };

        // Fresh icon each time; dispose the one we previously handed off.
        var fresh = LoadIcon(file);
        _icon.Icon = fresh;
        _activeIcon?.Dispose();
        _activeIcon = fresh;

        var unreadWord = _lastUnread > 0 ? Strings.Format("Tray_Unread", _lastUnread) : string.Empty;
        _icon.ToolTipText = _lastNotifications == NotificationStatus.Paused
            ? Strings.Format("Tray_StatusPaused", App.NAME, connectionWord, unreadWord)
            : Strings.Format("Tray_Status", App.NAME, connectionWord, unreadWord);

        _pauseItem.Header = _lastNotifications == NotificationStatus.Paused
            ? Strings.Get("Main_ResumeNotifications")
            : Strings.Get("Main_PauseNotifications");
    }

    private static System.Drawing.Icon LoadIcon(string fileName)
    {
        var uri = new Uri($"pack://application:,,,/assets/{fileName}", UriKind.Absolute);
        using var stream = Application.GetResourceStream(uri)!.Stream;
        // Pick the 32px frame — crisp at the DPI scales the tray typically uses.
        return new System.Drawing.Icon(stream, new System.Drawing.Size(32, 32));
    }

    public void Dispose()
    {
        Strings.Current.LanguageChanged -= OnLanguageChanged;
        _icon.Dispose();
        _activeIcon?.Dispose();
    }

    private sealed class RelayCommand(Action execute) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
        public event EventHandler? CanExecuteChanged
        {
            add { /* always executable */ }
            remove { /* always executable */ }
        }
    }
}
