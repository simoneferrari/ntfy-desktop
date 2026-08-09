namespace NtfyDesktop.Core.Localization;

/// <summary>
/// A piece of UI text that has not been translated yet: the key, plus whatever arguments its
/// message needs. View models hand these out instead of finished strings.
///
/// The reason is the failure mode of the obvious alternative. A view model that stores
/// <c>"Connected"</c> is holding text in whatever language was current when it ran, and a
/// language switch leaves it stale until something happens to recompute it — which is invisible
/// in review and shows up as a window that is half translated. Storing the key removes the
/// question: the value never goes stale because it was never resolved.
///
/// Bind one with <c>{loc:TrBind SomeProperty}</c>, which re-resolves it when the language
/// changes.
/// </summary>
public readonly record struct LocalizedText
{
    /// <param name="key">A constant from the generated <c>LocKeys</c>.</param>
    /// <param name="args">Positional arguments for the message, or null when it takes none.</param>
    public LocalizedText(string key, object?[]? args = null)
    {
        Key = key;
        Args = args;
    }

    private LocalizedText(string text, bool literal)
    {
        Key = text;
        Args = null;
        IsLiteral = literal;
    }

    /// <summary>The message key, or the text itself when <see cref="IsLiteral"/>.</summary>
    public string Key { get; }

    /// <summary>Positional arguments for the message, or null when it takes none.</summary>
    public object?[]? Args { get; }

    /// <summary>This is user data that passes through untranslated.</summary>
    public bool IsLiteral { get; }

    /// <summary>Renders as nothing. Use for "there is no message right now".</summary>
    public static readonly LocalizedText None = new(string.Empty);

    /// <summary>A key with arguments: <c>LocalizedText.Of(LocKeys.Feed.Subtitle.Topic, name)</c>.</summary>
    public static LocalizedText Of(string key, params object?[] args) =>
        new(key, args.Length == 0 ? null : args);

    /// <summary>Text that is not translatable because it came from the user or the server — a
    /// filename, a topic. Wrapping it keeps a property's type honest when only some of its
    /// values are translated.</summary>
    public static LocalizedText Literal(string text) => new(text, literal: true);

    public bool IsEmpty => string.IsNullOrEmpty(Key);

    /// <summary>Resolves against the language that is current *now*.</summary>
    public string Resolve() =>
        IsLiteral ? Key
        : IsEmpty ? string.Empty
        : Args is null ? Loc.T(Key)
        : Loc.T(Key, Args);

    /// <summary>So a stray <c>{Binding}</c> that misses <c>{loc:TrBind}</c> still shows text
    /// rather than the type name. It won't re-resolve on a language change, which is exactly the
    /// bug this type exists to prevent — bind it properly.</summary>
    public override string ToString() => Resolve();

    /// <summary>Lets a plain key be assigned directly: <c>Status = LocKeys.Status.Connected;</c></summary>
    public static implicit operator LocalizedText(string key) => new(key);
}
