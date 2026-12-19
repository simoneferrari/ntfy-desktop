using System.Globalization;
using System.Windows.Data;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Rules;
using NtfyDesktop.Features.Rules.Editor;
using NtfyDesktop.Features.Rules.Model;
using NtfyDesktop.Localization;

namespace NtfyDesktop.Features.Shell.Converters;

/// <summary>
/// Shows enum values in combo boxes with localized labels while the bound value stays the
/// enum (so persistence and matching logic are untouched). Null is the "any priority" choice
/// in matcher filters.
/// </summary>
public sealed class EnumDisplayConverter : IValueConverter, IMultiValueConverter
{
    public static EnumDisplayConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Format(value);

    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        Format(values.FirstOrDefault());

    private static string Format(object? value) => value switch
    {
        null => Strings.Get("Enum_AnyPriority"),
        Priority p => Strings.Get("Priority_" + p),
        MatchMode m => Strings.Get("Rule_MatchMode_" + m),
        KeyField f => Strings.Get("Rule_KeyField_" + f),
        KeyMode m => Strings.Get("Rule_KeyMode_" + m),
        KeyIdType t => Strings.Get("Rule_KeyId_" + t),
        DurationUnit u => Strings.Get("Rule_Duration_" + u),
        _ => value.ToString() ?? string.Empty,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
