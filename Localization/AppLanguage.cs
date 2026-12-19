namespace NtfyDesktop.Localization;

/// <summary>
/// The user's persisted language preference. <see cref="System"/> is the default for new
/// and existing installs: it follows the Windows display language, falling back to English
/// when that language isn't translated yet.
/// </summary>
public enum AppLanguage
{
    System = 0,
    English = 1,
    SimplifiedChinese = 2,
}

/// <summary>One entry in the Settings language picker.</summary>
public sealed record LanguageOption(AppLanguage Value, string DisplayName);
