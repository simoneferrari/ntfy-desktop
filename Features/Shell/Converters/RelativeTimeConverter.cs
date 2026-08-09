using System.Globalization;
using System.Windows.Data;
using NtfyDesktop.Core.Localization;

namespace NtfyDesktop.Features.Shell.Converters;

// "just now" / "5m ago" / "3h ago" / "yesterday" / absolute date for older entries.
public sealed class RelativeTimeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not DateTimeOffset ts) return string.Empty;

        var delta = DateTimeOffset.Now - ts;

        // Counted units go through the plural lookup: English's "5m" collapses to one form, but
        // most languages need the number to pick the wording.
        if (delta.TotalSeconds < 60) return Loc.T(LocKeys.Time.JustNow);
        if (delta.TotalMinutes < 60) return Loc.T(LocKeys.Time.MinutesAgo, (int)delta.TotalMinutes);
        if (delta.TotalHours < 24)   return Loc.T(LocKeys.Time.HoursAgo, (int)delta.TotalHours);
        if (delta.TotalDays < 2)     return Loc.T(LocKeys.Time.Yesterday);
        if (delta.TotalDays < 7)     return Loc.T(LocKeys.Time.DaysAgo, (int)delta.TotalDays);

        // Older entries fall back to an absolute date. The pattern is translatable (day/month
        // order and separators differ), and it's formatted with the UI language's culture so
        // the month name matches the rest of the row rather than the regional settings.
        //
        // A user-supplied translation can carry a pattern .NET rejects (an unclosed quote, a
        // stray "%"), and ToString throws on it. Everything else on this path swallows bad input
        // deliberately, and an exception out of a converter while the feed renders takes the
        // whole window down, so a broken pattern falls back to the English one.
        try
        {
            return ts.LocalDateTime.ToString(Loc.T(LocKeys.Time.AbsoluteFormat), CultureInfo.CurrentUICulture);
        }
        catch (FormatException)
        {
            return ts.LocalDateTime.ToString(Loc.Base(LocKeys.Time.AbsoluteFormat), CultureInfo.CurrentUICulture);
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
