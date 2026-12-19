using System.Globalization;
using System.Windows.Data;
using NtfyDesktop.Localization;

namespace NtfyDesktop.Features.Shell.Converters;

/// <summary>Pluralized/localized rule count for the pack list.</summary>
public sealed class RuleCountConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int count ? Strings.Format("Rules_RulesCount", count) : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
