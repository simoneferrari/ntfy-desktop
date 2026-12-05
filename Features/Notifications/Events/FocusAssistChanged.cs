using NtfyDesktop.Core.Messaging;

namespace NtfyDesktop.Features.Notifications.Events;

// The shell's notification state flipped into or out of Focus Assist (quiet hours,
// presentation/fullscreen). Consumers silence toasts and surface the state.
public record FocusAssistChanged(bool IsActive) : IEvent;
