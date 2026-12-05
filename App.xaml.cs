using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NtfyDesktop.Core.Messaging;
using Microsoft.Extensions.Hosting;
using NtfyDesktop.Domain;
using NtfyDesktop.Features;
using NtfyDesktop.Features.Compose;
using NtfyDesktop.Features.Connections;
using NtfyDesktop.Features.Connections.Events;
using NtfyDesktop.Features.Feed;
using NtfyDesktop.Features.History;
using NtfyDesktop.Features.Notifications;
using NtfyDesktop.Features.Notifications.Events;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Shell;
using NtfyDesktop.Features.Unread;
using NtfyDesktop.Features.Unread.Events;
using NtfyDesktop.Features.Updates;
using Wpf.Ui.Appearance;
using FeedViewModel = NtfyDesktop.Features.Feed.FeedViewModel;

namespace NtfyDesktop;

public partial class App : Application
{
    public const string NAME = "Ntfy Desktop";

    // Default data folder. Can be overridden at launch with --data-path <dir>.
    public static string DataPath { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NtfyDesktop");

    // Stable per-profile hash of the data folder. Drives both the single-instance
    // mutex and the activation named-pipe so different --data-path profiles run
    // fully independently.
    private static string DataPathHash()
    {
        var normalized = Path.GetFullPath(DataPath).ToUpperInvariant();
        var hash = normalized.Aggregate(2166136261u, (current, c) => (current ^ (byte) c) * 16777619u); // FNV-1a 32-bit
        return hash.ToString("X8");
    }

    private static string SingleInstanceMutexName() => $"NtfyDesktop_{DataPathHash()}_SingleInstance";
    private static string ActivationPipeName()      => $"NtfyDesktop_{DataPathHash()}_Activation";

    // Sent to the running instance when a plain relaunch (no activation URL) must
    // just bring the window back — the next show rebuilds it from the placement.
    private const string ShowActivation = "ntfy-desktop://show-window";

    private IHost? _host;
    private volatile MainWindow? _window;
    private int _releaseScheduled;
    private bool _showInFlight;

    // True while ShowMainWindowCore is on the stack: a minimize arriving then must not
    // close the window out from under Show(); the show tail closes it instead.
    internal bool IsShowingWindow => _showInFlight;
    private bool _startMinimized;
    private Mutex? _mutex;
    private TrayIconHost? _trayIcon;
    private SingleInstanceServer? _activationServer;

    // Stash a cold-start activation URL until the host is ready to handle it.
    private string? _pendingActivationUrl;

    public static IServiceProvider Services =>
        ((App)Current)._host?.Services
            ?? throw new InvalidOperationException("Host not started yet.");

    internal static void Trace(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "ntfy-trace.log"),
                $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}\n");
        }
        catch { /* tracing is best-effort */ }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Trace("startup in");

        _startMinimized = e.Args.Contains("--minimized", StringComparer.Ordinal);

        // --data-path <dir> or --data-path=<dir>: override the default data folder.
        // Must be set before anything else so AppSettings + HistoryRepository pick it up.
        for (var i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--data-path" && i + 1 < e.Args.Length)
            { DataPath = Path.GetFullPath(e.Args[i + 1]); break; }

            if (!e.Args[i].StartsWith("--data-path=", StringComparison.Ordinal)) continue;

            DataPath = Path.GetFullPath(e.Args[i]["--data-path=".Length..]); break;
        }

        // Pull any ntfy-desktop:// URL out of the args (toast click activation).
        var activationUrl = ExtractActivationUrl(e.Args);

        // Surface anything fatal during startup instead of silently dying.
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.ToString(), $"{NAME} — unhandled exception",
                MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            args.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            System.Windows.MessageBox.Show(args.ExceptionObject?.ToString() ?? "Unknown", $"{NAME} — fatal",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);

        _mutex = new Mutex(true, SingleInstanceMutexName(), out var isFirstInstance);
        if (!isFirstInstance)
        {
            // Another instance is already running for this data folder.
            //
            // A "view" toast button is self-contained (just a URL), so open it HERE rather
            // than forwarding: this freshly-launched, toast-activated process holds the
            // foreground grant, so ShellExecute brings the browser to the foreground. The
            // long-running instance does not have that grant and the page would only flash
            // in the taskbar. Everything else (show / http / copy) needs the running
            // instance's window + state, so forward it there and exit.
            if (TryParseViewActivation(activationUrl, out var viewUrl))
                SafeUrl.Open(viewUrl);
            else if (!string.IsNullOrEmpty(activationUrl))
                SingleInstanceServer.TryForward(ActivationPipeName(), activationUrl);
            else
                SingleInstanceServer.TryForward(ActivationPipeName(), ShowActivation);
            Shutdown(0);
            return;
        }

        // We're the first/only instance. Spin up the pipe listener so future
        // launches (e.g. another toast click) can forward their URLs to us.
        _activationServer = new SingleInstanceServer(ActivationPipeName());
        _activationServer.ActivationReceived += OnActivationReceived;
        _activationServer.Start();

        // Register the ntfy-desktop:// scheme so Windows knows how to dispatch
        // toast clicks back to this exe. Safe to re-apply on every launch.
        ProtocolRegistration.Apply();

        // Stash cold-start activation; routed below once the host is built and the
        // main window is reachable.
        _pendingActivationUrl = activationUrl;

        var builder = Host.CreateApplicationBuilder(e.Args);

        builder.Services.AddNtfyDesktop();

        _host = builder.Build();
        Trace("host built");

        _host.Services.UseMessaging();

        await _host.StartAsync();
        Trace("host started");

        ApplicationThemeManager.ApplySystemTheme();
        Trace("theme applied");

        // Pre-warm the feed VM so the SQLite backfill happens before the user
        // opens the window. By the time they click Show, Messages is populated.
        _ = _host.Services.GetRequiredService<FeedViewModel>();
        Trace("feed prewarmed");

        _trayIcon = new(this);
        Trace("tray built");

        // Tray reflects two independent axes — wire each.
        var conn = _host.Services.GetRequiredService<ConnectionManager>();
        Trace("conn resolved");
        var gate = _host.Services.GetRequiredService<NotificationGate>();
        Trace("gate resolved");

        var unread = _host.Services.GetRequiredService<UnreadTracker>();
        Trace("unread resolved");

        _trayIcon.SetConnectionStatus(conn.GetConnectionStatus());
        _trayIcon.SetNotificationStatus(gate.GlobalStatus);
        _trayIcon.SetSnoozeUntil(gate.GlobalSnoozeUntil);
        Trace("tray status primed");
        var focus = _host.Services.GetRequiredService<FocusAssistService>();
        _trayIcon.SetFocusAssist(focus.IsActive);
        _trayIcon.SetUnreadCount(unread.Total);
        Trace("tray primed");

        // Bus subscriptions marshaled to the UI thread, so the tray updates directly.
        var bus = _host.Services.GetRequiredService<EventBus>();
        Trace("bus resolved");
        bus.Subscribe<ConnectionStatusChanged>(this,
            _ => _trayIcon?.SetConnectionStatus(conn.GetConnectionStatus()), ThreadOption.UIThread);
        bus.Subscribe<NotificationsStatusChanged>(this, _ =>
        {
            _trayIcon?.SetNotificationStatus(gate.GlobalStatus);
            _trayIcon?.SetSnoozeUntil(gate.GlobalSnoozeUntil);
        }, ThreadOption.UIThread);
        bus.Subscribe<UnreadCountChanged>(this,
            _ => _trayIcon?.SetUnreadCount(unread.Total), ThreadOption.UIThread);
        bus.Subscribe<FocusAssistChanged>(this,
            e => _trayIcon?.SetFocusAssist(e.IsActive), ThreadOption.UIThread);

        // Cold-start activation: if launched directly by a toast click (no prior
        // instance), now that the host is up we can dispatch the URL. A plain launch
        // (no activation URL) just opens the window — minimized when it started in the
        // background (--minimized), which also leaves it closed to the tray.
        if (string.IsNullOrEmpty(_pendingActivationUrl))
        {
            ShowMainWindowCore(_startMinimized);
            return;
        }
        var url = _pendingActivationUrl;
        _pendingActivationUrl = null;
        DispatchActivation(url);
    }

    // Never block the pipe thread on the UI thread: a busy UI would otherwise hold the
    // pipe instance, so every later launch stalls and then drops its activation.
    private void OnActivationReceived(object? sender, string url) =>
        _ = Dispatcher.InvokeAsync(() =>
        {
            try { DispatchActivation(url); }
            catch { /* dispatch is best-effort; the app stays usable */ }
        });

    private void DispatchActivation(string url)
    {
        // A plain relaunch while the window is closed to the tray: just bring it back.
        if (string.Equals(url, ShowActivation, StringComparison.Ordinal))
        {
            ShowMainWindow();
            return;
        }

        // ntfy://[user[:pass]@]host/topic — ecosystem subscribe link: open the
        // add-topic dialog prefilled (creating the server first when unknown).
        if (TryParseNtfyLink(url, out var ntfyServer, out var ntfyTopic, out var ntfyUser, out var ntfyPassword))
        {
            ShowMainWindow();
            _window!.AddTopicPrefilled(ntfyServer, ntfyTopic, ntfyUser, ntfyPassword);
            return;
        }

        if (TryParseShowActivation(url, out var topicId))
        {
            ShowMainWindowCore(_startMinimized);
            _window!.NavigateToTopic(topicId);
            return;
        }

        // Cold start via a "view" toast button: this launched process holds the foreground
        // grant, so opening the URL brings the browser forward. (Warm starts open it in the
        // second instance and never reach here.)
        if (TryParseViewActivation(url, out var viewUrl))
        {
            SafeUrl.Open(viewUrl);
            return;
        }

        // Update-available toast click: just bring the window up — the banner there
        // carries the "Restart & update" action.
        if (TryParseUpdateActivation(url))
        {
            ShowMainWindowCore(_startMinimized);
            return;
        }

        if (TryParseActionActivation(url, out var msgId, out var actionIndex))
            _ = HandleActionActivationAsync(msgId, actionIndex);
    }

    // Runs a message action triggered from a toast button. Looks the message up in
    // history by id (it was stored before the toast fired), takes the indexed action,
    // and runs it through the same MessageActionInvoker the feed uses — so http is
    // confirmed before firing and the logic isn't duplicated. http brings the window
    // forward so its confirm dialog has focus; copy stays silent (no window pop).
    private async Task HandleActionActivationAsync(string messageId, int index)
    {
        var history = _host!.Services.GetRequiredService<HistoryRepository>();
        var message = history.GetByMessageId(messageId);

        if (message?.Actions is not { } actions || index < 0 || index >= actions.Count) return;

        var action = actions[index];
        if (!action.IsSupported) return;

        if (action.IsHttp) ShowMainWindowCore(_startMinimized);

        await _host.Services.GetRequiredService<MessageActionInvoker>().InvokeAsync(action);
    }

    // ntfy://host/topic — the ntfy ecosystem link form. Credentials in the URL become
    // Basic auth on the created server (ntfy links use user:pass@ for that purpose).
    private static bool TryParseNtfyLink(string? url, out string serverUrl, out string topicName,
        out string? username, out string? password)
    {
        serverUrl = topicName = string.Empty;
        username = password = null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, ProtocolRegistration.NTFY_SCHEME, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;

        var name = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/').Split('/')[0]);
        if (!Regex.IsMatch(name, "^[-_A-Za-z0-9]{1,64}$")) return false;

        serverUrl = $"https://{uri.Authority}";
        topicName = name;

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);
            username = Uri.UnescapeDataString(parts[0]);
            password = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
        }

        return true;
    }

    // ntfy-desktop://show?topic=<TopicId>
    private static bool TryParseShowActivation(string url, out Guid topicId)
    {
        topicId = Guid.Empty;

        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, ProtocolRegistration.SCHEME, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "show", StringComparison.OrdinalIgnoreCase)) return false;

        // Minimal query parsing — no System.Web dependency. Format: ?topic=<guid>
        var q = uri.Query;
        if (string.IsNullOrEmpty(q)) return false;
        if (q.StartsWith('?')) q = q[1..];

        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) continue;
            var key = Uri.UnescapeDataString(pair[..eq]);
            var value = Uri.UnescapeDataString(pair[(eq + 1)..]);
            if (string.Equals(key, "topic", StringComparison.OrdinalIgnoreCase))
                Guid.TryParse(value, out topicId);
        }

        return topicId != Guid.Empty;
    }

    // ntfy-desktop://view?url=<http(s) URL>. Only http/https pass (SafeUrl), so a malicious
    // publisher can't smuggle a file:// or custom-scheme target through a toast button.
    private static bool TryParseViewActivation(string? url, out string viewUrl)
    {
        viewUrl = string.Empty;

        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, ProtocolRegistration.SCHEME, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "view", StringComparison.OrdinalIgnoreCase)) return false;

        var q = uri.Query;
        if (string.IsNullOrEmpty(q)) return false;
        if (q.StartsWith('?')) q = q[1..];

        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) continue;
            var key = Uri.UnescapeDataString(pair[..eq]);
            var value = Uri.UnescapeDataString(pair[(eq + 1)..]);
            if (string.Equals(key, "url", StringComparison.OrdinalIgnoreCase)) viewUrl = value;
        }

        return SafeUrl.IsAllowed(viewUrl);
    }

    // ntfy-desktop://update — fired by the "update available" toast. No payload; the
    // app just needs to come forward so the banner is visible.
    private static bool TryParseUpdateActivation(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, ProtocolRegistration.SCHEME, StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(uri.Host, "update", StringComparison.OrdinalIgnoreCase);
    }

    // ntfy-desktop://action?msg=<MessageId>&i=<ActionIndex>
    private static bool TryParseActionActivation(string url, out string messageId, out int index)
    {
        messageId = string.Empty;
        index = -1;

        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, ProtocolRegistration.SCHEME, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "action", StringComparison.OrdinalIgnoreCase)) return false;

        // Minimal query parsing — no System.Web dependency. Format: ?msg=<id>&i=<index>
        var q = uri.Query;
        if (string.IsNullOrEmpty(q)) return false;
        if (q.StartsWith('?')) q = q[1..];

        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) continue;
            var key = Uri.UnescapeDataString(pair[..eq]);
            var value = Uri.UnescapeDataString(pair[(eq + 1)..]);
            if (string.Equals(key, "msg", StringComparison.OrdinalIgnoreCase)) messageId = value;
            else if (string.Equals(key, "i", StringComparison.OrdinalIgnoreCase)) int.TryParse(value, out index);
        }

        return messageId.Length > 0 && index >= 0;
    }

    private static string? ExtractActivationUrl(string[] args) =>
        args.FirstOrDefault(a =>
            a.StartsWith(ProtocolRegistration.SCHEME + "://", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(ProtocolRegistration.NTFY_SCHEME + "://", StringComparison.OrdinalIgnoreCase));

    public void ShowMainWindow() => ShowMainWindowCore(false);

    public void ShowCompose()
    {
        var window = _host!.Services.GetRequiredService<ComposeWindow>();
        if (_window is { IsVisible: true }) window.Owner = _window;
        window.Show();
    }

    private void ShowMainWindowCore(bool minimized)
    {
        _showInFlight = true;
        try
        {
            ShowMainWindowCoreCore(minimized);
        }
        finally
        {
            _showInFlight = false;
        }
    }

    private void ShowMainWindowCoreCore(bool minimized)
    {
        Trace($"show-core in minimized={minimized}");
        if (_window == null)
        {
            _window = _host!.Services.GetRequiredService<MainWindow>();
            _window.Closed += OnMainWindowClosed;
            MainWindow = _window;
        }

        var window = _window;
        Trace($"show-core window={window.GetHashCode()} visible={window.IsVisible} state={window.WindowState} loaded={window.IsLoaded}");

        if (minimized)
        {
            // Appear minimized and unfocused; then close the window and release the
            // tree (batch runs, autostart-style shows).
            void CloseOnce(object? sender, RoutedEventArgs e)
            {
                window.Loaded -= CloseOnce;
                window.Close();
            }

            window.ShowActivated = false;
            window.PrepareUnfocusedShow();
            if (!window.IsVisible) window.Show();
            window.WindowState = WindowState.Minimized;
            if (window.IsLoaded) CloseOnce(null, new RoutedEventArgs()); else window.Loaded += CloseOnce;
            return;
        }

        // Creating the HWND at the final maximized size makes the first layout — and the
        // UI Automation events that layout raises — run inside Show(), which crawls while
        // a UIA client is attached. Start normal and re-maximize once Show has returned,
        // so the window is up first.
        var willShow = !window.IsVisible;
        if (willShow && window.WindowState == WindowState.Maximized)
            window.PrepareUnfocusedShow();

        if (willShow)
            window.Show();

        Trace($"show-core after-show visible={window.IsVisible} state={window.WindowState}");

        // Show() costs minutes on a loaded box, so the user can minimize (which closes the
        // window) or close it while Show() is still on the stack; the tail must not touch
        // the stale instance.
        if (!ReferenceEquals(_window, window) || !window.IsLoaded)
        {
            Trace("show-core window gone during show");
            return;
        }

        // Minimized during the show: honor it and release instead of re-maximizing.
        if (window.WindowState == WindowState.Minimized)
        {
            Trace("show-core minimized during show");
            window.Close();
            return;
        }

        if (willShow)
            window.WindowState = window.RestoreWindowState;

        window.Activate();
        // The topmost flip forces the window forward, but each toggle is a SetWindowPos;
        // only pay it when activation did not stick.
        if (!window.IsActive)
        {
            window.Topmost = true;
            window.Topmost = false;
        }
        window.Focus();
        Trace($"show-core done visible={window.IsVisible} state={window.WindowState}");
    }

    // The window closes for real whenever it leaves the foreground (tray close or
    // minimize) so its visual tree can be collected; the next show rebuilds it.
    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        Trace("closed");
        var window = sender as MainWindow;
        if (window != null) window.Closed -= OnMainWindowClosed;
        _window = null;
        if (ReferenceEquals(MainWindow, window)) MainWindow = null;

        // The closed tree is unreachable now. Let the close stack unwind (`Closed` is
        // still on it), then collect eagerly — an idle tray app may not allocate enough
        // to trigger a GC for a long time — and hand the freed pages back to the OS.
        // One release at a time: back-to-back closes would otherwise stack full GCs.
        if (Interlocked.Exchange(ref _releaseScheduled, 1) == 0)
            _ = ReleaseWindowMemoryAsync();
    }

    private async Task ReleaseWindowMemoryAsync()
    {
        try
        {
            await Task.Delay(4000).ConfigureAwait(false);

            // A show may have rebuilt the window meanwhile; trimming then would page its
            // fresh working set out under the user. The next close re-schedules.
            if (_window is not null) return;

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            using var self = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(self.Handle, -1, -1);
        }
        finally
        {
            Volatile.Write(ref _releaseScheduled, 0);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);

    public void TogglePause()
    {
        var gate = _host!.Services.GetRequiredService<NotificationGate>();
        gate.TogglePause();
    }

    public void SnoozeAll(TimeSpan duration)
    {
        var gate = _host!.Services.GetRequiredService<NotificationGate>();
        gate.SnoozeAll(DateTimeOffset.UtcNow + duration);
    }

    public void SnoozeAllUntilTomorrow()
    {
        var gate = _host!.Services.GetRequiredService<NotificationGate>();
        gate.SnoozeAll(NotificationGate.UntilTomorrow());
    }

    public void UnsnoozeAll()
    {
        var gate = _host!.Services.GetRequiredService<NotificationGate>();
        gate.UnsnoozeAll();
    }

    public async void DisconnectAllConnections()
    {
        var conn = _host!.Services.GetRequiredService<ConnectionManager>();
        await conn.DisconnectAllAsync();
    }

    public async void ReconnectAllConnections()
    {
        // Hard reset: tears down all sockets and brings them back up. The plain
        // ApplySettingsAsync would no-op now that it's idempotent.
        var conn = _host!.Services.GetRequiredService<ConnectionManager>();
        await conn.RestartAllAsync();
    }

    // Whether auto-update is operative (a Velopack install). Drives whether the
    // tray's "Check for updates" item is shown.
    public bool UpdatesSupported =>
        _host!.Services.GetRequiredService<UpdateService>().IsSupported;

    // Manual update check from the tray. CheckAsync raises the banner + toast itself
    // when something's found; here we only add the "nothing to do" feedback, since
    // the window is usually closed when checking from the tray.
    public async void CheckForUpdates()
    {
        var updates = _host!.Services.GetRequiredService<UpdateService>();
        var toasts = _host.Services.GetRequiredService<ToastNotifier>();

        switch (await updates.CheckAsync())
        {
            case UpdateCheckResult.UpToDate: toasts.ShowUpToDate();        break;
            case UpdateCheckResult.Failed:   toasts.ShowUpdateCheckFailed(); break;
            // UpdateAvailable already surfaced by CheckAsync; NotSupported can't reach
            // here (the menu item is hidden unless UpdatesSupported).
        }
    }

    public void QuitApp()
    {
        _window?.Close();
        Shutdown(0);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _activationServer?.Dispose();
        _trayIcon?.Dispose();

        // Flush the latest window placement (kept current in-memory as the window moves)
        // so quitting from the tray with the window still open persists its size/state.
        if (_host != null)
        {
            try { _host.Services.GetRequiredService<AppSettings>().Save(); }
            catch { /* best-effort */ }
        }

        if (_host != null)
        {
            try
            {
                await _host.StopAsync(TimeSpan.FromSeconds(3));
            }
            catch { /* shutdown best-effort */ }
            _host.Dispose();
        }

        _mutex?.ReleaseMutex();
        _mutex?.Dispose();

        base.OnExit(e);
    }
}
