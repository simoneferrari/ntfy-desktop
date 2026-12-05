using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using H.NotifyIcon;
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
    private readonly MenuItem _pauseItem;
    private readonly ContextMenu _menu;

    // The icon currently handed to the tray. H.NotifyIcon disposes the icon it's
    // given when a new one replaces it, so we hand it a *fresh* icon each render
    // and dispose the previous one ourselves — never reuse an instance.
    private System.Drawing.Icon? _activeIcon;

    private ConnectionStatus _lastConnection = ConnectionStatus.Disconnected;
    private NotificationStatus _lastNotifications = NotificationStatus.Active;
    private int _lastUnread;
    private DateTimeOffset? _snoozeUntil;
    private bool _focusAssist;

    private readonly MenuItem _snoozeMenu;
    private readonly MenuItem _snoozeOff;

    public TrayIconHost(App app)
    {
        _pauseItem = new MenuItem
        {
            Header = "Pause notifications",
            Command = new RelayCommand(app.TogglePause),
        };

        _snoozeOff = new MenuItem
        {
            Header = "Off",
            Command = new RelayCommand(app.UnsnoozeAll),
        };

        _snoozeMenu = new MenuItem { Header = "Snooze" };
        _snoozeMenu.Items.Add(_snoozeOff);
        _snoozeMenu.Items.Add(new MenuItem
        {
            Header = "For 1 hour",
            Command = new RelayCommand(() => app.SnoozeAll(TimeSpan.FromHours(1))),
        });
        _snoozeMenu.Items.Add(new MenuItem
        {
            Header = "For 8 hours",
            Command = new RelayCommand(() => app.SnoozeAll(TimeSpan.FromHours(8))),
        });
        _snoozeMenu.Items.Add(new MenuItem
        {
            Header = "Until tomorrow",
            Command = new RelayCommand(app.SnoozeAllUntilTomorrow),
        });

        _menu = BuildContextMenu(app, _pauseItem, _snoozeMenu);
        _icon = new TaskbarIcon
        {
            ToolTipText = App.NAME,
            ContextMenu = _menu,
            LeftClickCommand = new RelayCommand(app.ShowMainWindow),
            NoLeftClickDelay = true,
        };

        Render();
        _icon.ForceCreate();
        _icon.TrayRightMouseUp += (_, _) => App.Trace("tray right-up");

        // The first open physically creates the popup and instantiates every MenuItem
        // template (WPF-UI styles) — that is the delay the user sees on the first
        // right-click. Pay it now, off-screen, while nothing is waiting on it.
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, PrewarmMenu);
    }

    private void PrewarmMenu()
    {
        var started = Stopwatch.StartNew();
        _menu.Placement = PlacementMode.AbsolutePoint;
        _menu.HorizontalOffset = -12000;
        _menu.VerticalOffset = -12000;
        _menu.IsOpen = true;
        _menu.IsOpen = false;
        _menu.ClearValue(ContextMenu.HorizontalOffsetProperty);
        _menu.ClearValue(ContextMenu.VerticalOffsetProperty);
        App.Trace($"tray menu prewarmed in {started.ElapsedMilliseconds}ms");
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

    public void SetSnoozeUntil(DateTimeOffset? until)
    {
        if (until == _snoozeUntil) return;
        _snoozeUntil = until;
        Render();
    }

    public void SetFocusAssist(bool active)
    {
        if (active == _focusAssist) return;
        _focusAssist = active;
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
            ConnectionStatus.Connected    => ("tray-connected.ico",    "connected"),
            ConnectionStatus.Degraded     => ("tray-degraded.ico",     "reconnecting"),
            ConnectionStatus.Disconnected => ("tray-disconnected.ico", "disconnected"),
            _                             => ("tray-disconnected.ico", "—"),
        };

        // Fresh icon each time; dispose the one we previously handed off.
        var fresh = LoadIcon(file);
        _icon.Icon = fresh;
        _activeIcon?.Dispose();
        _activeIcon = fresh;

        var unreadWord = _lastUnread > 0 ? $", {_lastUnread} unread" : string.Empty;
        var focusWord = _focusAssist ? ", Focus Assist on (silent)" : string.Empty;
        var snoozed = _lastNotifications == NotificationStatus.Snoozed;
        _icon.ToolTipText = _lastNotifications switch
        {
            NotificationStatus.Paused =>
                $"{App.NAME} — {connectionWord}, ",
            NotificationStatus.Snoozed =>
                $"{App.NAME} — {connectionWord}, snoozed until {NotificationGate.FormatUntil(_snoozeUntil)}{unreadWord}{focusWord}",
            _ => $"{App.NAME} — {connectionWord}{unreadWord}{focusWord}",
        };

        _pauseItem.Header = _lastNotifications is NotificationStatus.Paused or NotificationStatus.Snoozed
            ? "Resume notifications"
            : "Pause notifications";
        _snoozeMenu.Header = snoozed
            ? $"Snoozed until {NotificationGate.FormatUntil(_snoozeUntil)}"
            : "Snooze";
        _snoozeOff.IsEnabled = snoozed;
    }

    private static System.Drawing.Icon LoadIcon(string fileName)
    {
        var uri = new Uri($"pack://application:,,,/assets/{fileName}", UriKind.Absolute);
        using var stream = Application.GetResourceStream(uri)!.Stream;
        // Pick the 32px frame — crisp at the DPI scales the tray typically uses.
        return new System.Drawing.Icon(stream, new System.Drawing.Size(32, 32));
    }

    private static ContextMenu BuildContextMenu(App app, MenuItem pauseItem, MenuItem snoozeMenu)
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => App.Trace("tray menu opened");
        menu.Closed += (_, _) => App.Trace("tray menu closed");
        menu.Items.Add(new MenuItem { Header = "Show", Command = new RelayCommand(app.ShowMainWindow) });
        menu.Items.Add(new MenuItem { Header = "Compose…", Command = new RelayCommand(app.ShowCompose) });
        menu.Items.Add(new Separator());
        menu.Items.Add(pauseItem);
        menu.Items.Add(snoozeMenu);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Disconnect all", Command = new RelayCommand(app.DisconnectAllConnections) });
        menu.Items.Add(new MenuItem { Header = "Reconnect all",  Command = new RelayCommand(app.ReconnectAllConnections) });

        // Manual update check — only when auto-update is operative (a Velopack install).
        if (app.UpdatesSupported)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Check for updates", Command = new RelayCommand(app.CheckForUpdates) });
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Quit", Command = new RelayCommand(app.QuitApp) });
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
