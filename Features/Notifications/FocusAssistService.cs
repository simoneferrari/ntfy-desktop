using System.Runtime.InteropServices;
using NtfyDesktop.Core.Messaging;
using NtfyDesktop.Features.Notifications.Events;

namespace NtfyDesktop.Features.Notifications;

// Polls the shell for the current notification state so the app can adapt while
// Windows Focus Assist (quiet hours) silences toasts. SHQueryUserNotificationState
// needs no user permission grant, unlike UserNotificationListener.
public sealed class FocusAssistService : IDisposable
{
    private enum UserNotificationState
    {
        NotPresent = 1,
        Busy,
        RunningD3DFullScreen,
        PresentationMode,
        AcceptsNotifications,
        QuietTime,
        App,
    }

    private readonly Timer _poll;
    private bool _active;

    public FocusAssistService()
    {
        _poll = new Timer(_ => Poll(), null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    public bool IsActive => _active;

    private void Poll()
    {
        var active = Query() is UserNotificationState.QuietTime
            or UserNotificationState.PresentationMode
            or UserNotificationState.RunningD3DFullScreen
            or UserNotificationState.Busy;

        if (active == _active) return;
        _active = active;
        new FocusAssistChanged(active).PublishAsync();
    }

    private static UserNotificationState Query()
    {
        try
        {
            return SHQueryUserNotificationState(out var state) == 0
                ? (UserNotificationState)state
                : UserNotificationState.AcceptsNotifications;
        }
        catch
        {
            return UserNotificationState.AcceptsNotifications;
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    public void Dispose() => _poll.Dispose();
}
