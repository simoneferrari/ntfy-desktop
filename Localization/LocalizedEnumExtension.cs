using System.Windows.Data;
using System.Windows.Markup;
using NtfyDesktop.Features.Shell.Converters;

namespace NtfyDesktop.Localization;

/// <summary>
/// XAML markup extension for enum values inside item templates:
/// <c>{loc:LocalizedEnum}</c>. It is a multi-binding on the current enum value plus the
/// localization revision, so selected combo-box labels update immediately on a language
/// switch (a plain converter binding would stay in the old language until re-created).
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocalizedEnumExtension : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Converter = EnumDisplayConverter.Instance };
        binding.Bindings.Add(new Binding());
        binding.Bindings.Add(new Binding(nameof(LocalizationService.Revision))
        {
            Source = LocalizationService.Instance,
            Mode = BindingMode.OneWay,
        });
        return binding.ProvideValue(serviceProvider);
    }
}
