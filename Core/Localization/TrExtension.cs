using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace NtfyDesktop.Core.Localization;

/// <summary>
/// XAML markup extension for a translated string: <c>Text="{loc:Tr feed.empty.title}"</c>.
///
/// It expands to a binding rather than a plain string so the text re-resolves when the language
/// changes — that's what makes switching language take effect without restarting. The binding
/// targets <see cref="LocalizationManager.Revision"/> (which changes on every switch) and the
/// converter turns that notification into a fresh lookup of this extension's key.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    private static readonly KeyLookupConverter _converter = new();

    public TrExtension() { }

    public TrExtension(string key) => Key = key;

    /// <summary>Key into the translation files.</summary>
    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding(nameof(LocalizationManager.Revision))
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
            Converter = _converter,
            ConverterParameter = Key,
        };

        return binding.ProvideValue(serviceProvider);
    }

    /// <summary>Ignores the revision it's handed and returns the current text for the key.</summary>
    private sealed class KeyLookupConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            parameter is string key ? Loc.T(key) : string.Empty;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
