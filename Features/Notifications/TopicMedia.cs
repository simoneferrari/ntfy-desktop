using System.IO;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Features.Notifications;

// A bindable sound/icon choice for the topic editor (a record gives real
// properties; WPF data binding does not resolve ValueTuple fields).
public sealed record MediaChoice(string Label, string Value);

// Per-topic toast sound/icon choices and their file resolution.
// TopicSettings stores ""/null (priority default / app icon), "lib:<file>" for the
// bundled library, or "custom:<file>" for a copy under the data dir (so the user's
// source file moving can't break the toast).
public static class TopicMedia
{
    public static readonly IReadOnlyList<MediaChoice> Sounds = new[]
    {
        new MediaChoice("Chime", "lib:chime.wav"),
        new MediaChoice("Ping", "lib:ping.wav"),
        new MediaChoice("Bell", "lib:bell.wav"),
        new MediaChoice("Alert", "lib:alert.wav"),
    };

    public static readonly IReadOnlyList<MediaChoice> Icons = new[]
    {
        new MediaChoice("Bell", "lib:topic-bell.png"),
        new MediaChoice("Envelope", "lib:topic-envelope.png"),
        new MediaChoice("Chat", "lib:topic-chat.png"),
        new MediaChoice("Alert", "lib:topic-alert.png"),
    };

    public static string SoundsFolder => Path.Combine(App.DataPath, "sounds");
    public static string IconsFolder => Path.Combine(App.DataPath, "icons");

    public static string? ResolveSound(string? choice) => Resolve(choice, SoundsFolder, "sounds");
    public static string? ResolveIcon(string? choice) => Resolve(choice, IconsFolder, "icons");

    private static string? Resolve(string? choice, string customFolder, string libraryFolder)
    {
        if (string.IsNullOrWhiteSpace(choice)) return null;

        var path = choice.StartsWith("lib:", StringComparison.Ordinal)
            ? Path.Combine(AppContext.BaseDirectory, "assets", libraryFolder, choice[4..])
            : choice.StartsWith("custom:", StringComparison.Ordinal)
                ? Path.Combine(customFolder, choice[7..])
                : null;

        return path is not null && File.Exists(path) ? path : null;
    }

    /// <summary>Copies a picked file into the data dir and returns the stored choice.
    /// Sounds must be PCM wav (the preview and toast fallback use SoundPlayer).</summary>
    public static string Import(string source, bool sound)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (sound && extension != ".wav")
            throw new ArgumentException("Only .wav sounds are supported.", nameof(source));

        var folder = sound ? SoundsFolder : IconsFolder;
        Directory.CreateDirectory(folder);
        var name = $"{Guid.NewGuid():N}{extension}";
        File.Copy(source, Path.Combine(folder, name), overwrite: true);
        return $"custom:{name}";
    }

    public static string? FileUri(string? path) => path is null ? null : new Uri(path).AbsoluteUri;

    // Plays the resolved wav off the UI thread so preview and toast sound never block.
    public static void Play(string? choice)
    {
        var path = ResolveSound(choice);
        if (path is null) return;

        _ = Task.Run(() =>
        {
            try
            {
                using var player = new System.Media.SoundPlayer(path);
                player.PlaySync();
            }
            catch { /* sound is decorative */ }
        });
    }
}
