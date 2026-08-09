using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace NtfyDesktop.Core.Localization;

/// <summary>
/// Binds a <see cref="LocalizedText"/> exposed by a view model:
/// <c>Text="{loc:TrBind ConnectionStatus}"</c>.
///
/// Where <see cref="TrExtension"/> carries a key written in the XAML, this one takes the key
/// from the bound property at runtime. It listens to the language revision as well as to the
/// property, because the value itself doesn't change when the language does — only what it
/// renders to.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrBindExtension : MarkupExtension
{
    private static readonly TextConverter _converter = new();

    public TrBindExtension() { }

    public TrBindExtension(PropertyPath path) => Path = path;

    /// <summary>Path to the view model's <see cref="LocalizedText"/> property.</summary>
    [ConstructorArgument("path")]
    public PropertyPath? Path { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Converter = _converter, Mode = BindingMode.OneWay };
        binding.Bindings.Add(new Binding { Path = Path });
        binding.Bindings.Add(new Binding(nameof(LocalizationManager.Revision))
        {
            Source = LocalizationManager.Instance,
        });

        return binding.ProvideValue(serviceProvider);
    }

    private sealed class TextConverter : IMultiValueConverter
    {
        // Null in, null out: a null LocalizedText? means "no text at all", which for a ToolTip
        // is the difference between no tooltip and an empty grey box.
        public object? Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
            values.Length == 0 || values[0] is null ? null
            : values[0] is LocalizedText text ? text.Resolve()
            : values[0] is string key && key.Length > 0 ? Loc.T(key)
            : null;

        public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
