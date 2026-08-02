using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using H.NotifyIcon;
using NtfyDesktop.Core.Localization;
using NtfyDesktop.Features.Connections;
using NtfyDesktop.Features.Notifications;

namespace NtfyDesktop.Features.Shell;

// Owns the system-tray icon: the app's bell glyph on a background coloured by
// connection status (green / amber / red), so health reads at a glance without
// opening the window. Pause is independent — it doesn't change the icon (sockets
// aren't unhealthy when paused); it only flips the menu item label and tooltip.
internal sealed class TrayIconHost : IDisposable
{
    private readonly TaskbarIcon _icon;

    // Re-created by BuildContextMenu, because a language switch rebuilds the whole menu and a
    // MenuItem can only belong to one menu at a time (WPF throws on reparenting a logical child).
    private MenuItem _pauseItem = null!;

    // The icon currently handed to the tray. H.NotifyIcon disposes the icon it's
    // given when a new one replaces it, so we hand it a *fresh* icon each render
    // and dispose the previous one ourselves — never reuse an instance.
    private System.Drawing.Icon? _activeIcon;

    private ConnectionStatus _lastConnection = ConnectionStatus.Disconnected;
    private NotificationStatus _lastNotifications = NotificationStatus.Active;
    private int _lastUnread;

    public TrayIconHost(App app)
    {
        _icon = new TaskbarIcon
        {
            ToolTipText = App.NAME,
            ContextMenu = BuildContextMenu(app),
            LeftClickCommand = new RelayCommand(app.ShowMainWindow),
            NoLeftClickDelay = true,
        };

        // The menu is built from plain strings, so a language switch has to rebuild it —
        // Render() only refreshes the tooltip and the pause item's label.
        LocalizationManager.Instance.LanguageChanged += () =>
        {
            _icon.ContextMenu = BuildContextMenu(app);
            Render();
        };

        Render();
        _icon.ForceCreate();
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
        var (file, statusKey) = _lastConnection switch
        {
            ConnectionStatus.Connected    => ("tray-connected.ico",    "tray.status.connected"),
            ConnectionStatus.Degraded     => ("tray-degraded.ico",     "tray.status.reconnecting"),
            ConnectionStatus.Disconnected => ("tray-disconnected.ico", "tray.status.disconnected"),
            _                             => ("tray-disconnected.ico", "status.unknown"),
        };

        // Fresh icon each time; dispose the one we previously handed off.
        var fresh = LoadIcon(file);
        _icon.Icon = fresh;
        _activeIcon?.Dispose();
        _activeIcon = fresh;

        // Built from three parts (state, pause, unread) so a translation can order them
        // naturally instead of being forced into the English "a, b, c" shape.
        var state = Loc.T(statusKey);
        if (_lastNotifications == NotificationStatus.Paused)
            state = Loc.T("tray.tooltip.paused", state);
        if (_lastUnread > 0)
            state = Loc.Plural("tray.tooltip.unread", _lastUnread, state);

        _icon.ToolTipText = Loc.T("tray.tooltip", App.NAME, state);

        _pauseItem.Header = Loc.T(_lastNotifications == NotificationStatus.Paused
            ? "notifications.resume"
            : "notifications.pause");
    }

    private static System.Drawing.Icon LoadIcon(string fileName)
    {
        var uri = new Uri($"pack://application:,,,/assets/{fileName}", UriKind.Absolute);
        using var stream = Application.GetResourceStream(uri)!.Stream;
        // Pick the 32px frame — crisp at the DPI scales the tray typically uses.
        return new System.Drawing.Icon(stream, new System.Drawing.Size(32, 32));
    }

    private ContextMenu BuildContextMenu(App app)
    {
        _pauseItem = new MenuItem
        {
            Header = Loc.T("notifications.pause"),
            Command = new RelayCommand(app.TogglePause),
        };

        var menu = new ContextMenu { FlowDirection = LocalizationManager.Instance.FlowDirection };
        menu.Items.Add(new MenuItem { Header = Loc.T("tray.show"), Command = new RelayCommand(app.ShowMainWindow) });
        menu.Items.Add(new Separator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = Loc.T("connections.disconnectAll"), Command = new RelayCommand(app.DisconnectAllConnections) });
        menu.Items.Add(new MenuItem { Header = Loc.T("connections.reconnectAll"),  Command = new RelayCommand(app.ReconnectAllConnections) });

        // Manual update check — only when auto-update is operative (a Velopack install).
        if (app.UpdatesSupported)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = Loc.T("settings.checkNow.button"), Command = new RelayCommand(app.CheckForUpdates) });
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = Loc.T("tray.quit"), Command = new RelayCommand(app.QuitApp) });
        return menu;
    }

    public void Dispose()
    {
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
