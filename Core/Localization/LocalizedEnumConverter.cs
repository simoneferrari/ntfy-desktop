using System.Globalization;
using System.Windows.Data;

namespace NtfyDesktop.Core.Localization;

/// <summary>
/// Renders an enum value through the translation files, using the key
/// <c>enum.&lt;TypeName&gt;.&lt;ValueName&gt;</c>. Enums are bound straight into combo boxes
/// (their <c>ToString()</c> was the label), so this is what gives those pickers translated text
/// without changing what the bindings actually carry.
///
/// A null value renders the key passed as <c>ConverterParameter</c> — used for the
/// "any priority" slot in the rule matcher, whose item list is deliberately nullable.
/// </summary>
public sealed class LocalizedEnumConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Label(value, parameter as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    internal static string Label(object? value, string? nullKey) =>
        value is null
            ? (nullKey is null ? string.Empty : Loc.T(nullKey))
            : Loc.T($"Enum.{value.GetType().Name}.{value}");
}

/// <summary>
/// <see cref="LocalizedEnumConverter"/> with the active-language revision as a second input, so
/// the label re-resolves when the language changes while the list is on screen. The value
/// itself never changes, so a plain binding would keep showing the old language until the view
/// was rebuilt.
/// </summary>
public sealed class LocalizedEnumMultiConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        Label(values.Length > 0 ? values[0] : null, parameter as string);

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static string Label(object? value, string? nullKey) =>
        LocalizedEnumConverter.Label(value, nullKey);
}
