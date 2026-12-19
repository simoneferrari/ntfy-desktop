using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Localization;

namespace NtfyDesktop.Tests.Localization;

public class LocalizationTests
{
    [Fact]
    public void Resources_AreComplete_AndUseMatchingPlaceholders()
    {
        var service = new LocalizationService(CultureInfo.GetCultureInfo("en-US"));

        Assert.NotEmpty(service.EnglishStrings);
        Assert.Equal(service.EnglishStrings.Keys.Order(), service.SimplifiedChineseStrings.Keys.Order());
        foreach (var (key, english) in service.EnglishStrings)
        {
            Assert.False(string.IsNullOrWhiteSpace(english), $"English value for '{key}' is empty.");
            Assert.False(string.IsNullOrWhiteSpace(service.SimplifiedChineseStrings[key]),
                $"Simplified Chinese value for '{key}' is empty.");
            Assert.Equal(Placeholders(english), Placeholders(service.SimplifiedChineseStrings[key]));
        }
    }

    [Theory]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-SG", "zh-CN")]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh-Hans-CN", "zh-CN")]
    [InlineData("zh", "zh-CN")]
    [InlineData("en-US", "en-US")]
    [InlineData("fr-FR", "en-US")]
    [InlineData("ja-JP", "en-US")]
    [InlineData("zh-TW", "en-US")]
    [InlineData("zh-HK", "en-US")]
    [InlineData("zh-Hant", "en-US")]
    public void FollowSystem_ResolvesSupportedCultures(string systemCulture, string expected)
    {
        var culture = CultureInfo.GetCultureInfo(systemCulture);
        Assert.Equal(expected, LocalizationService.ResolveCultureName(AppLanguage.System, culture));
    }

    [Fact]
    public void ExplicitChoice_OverridesSystemCulture()
    {
        var englishSystem = CultureInfo.GetCultureInfo("en-US");
        var chineseSystem = CultureInfo.GetCultureInfo("zh-CN");

        Assert.Equal("zh-CN", LocalizationService.ResolveCultureName(AppLanguage.SimplifiedChinese, englishSystem));
        Assert.Equal("en-US", LocalizationService.ResolveCultureName(AppLanguage.English, chineseSystem));
    }

    [Fact]
    public void Apply_SwitchesStringsImmediately_AndNotifiesBindings()
    {
        var previousUi = CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentCulture;
        var previousDefaultUi = CultureInfo.DefaultThreadCurrentUICulture;
        var previousDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        try
        {
            var service = new LocalizationService(CultureInfo.GetCultureInfo("en-US"));
            var changedProperties = new List<string?>();
            var languageChanges = 0;
            service.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);
            service.LanguageChanged += (_, _) => languageChanges++;

            Assert.Equal("Settings", service["Settings_Title"]);

            service.Apply(AppLanguage.SimplifiedChinese);

            Assert.Equal(AppLanguage.SimplifiedChinese, service.Preference);
            Assert.Equal("zh-CN", service.EffectiveCultureName);
            Assert.Equal("设置", service["Settings_Title"]);
            Assert.Contains("跟随系统", service.LanguageOptions.Select(o => o.DisplayName));
            Assert.Contains("简体中文", service.LanguageOptions.Select(o => o.DisplayName));
            Assert.Equal("zh-CN", CultureInfo.CurrentUICulture.Name);
            Assert.Equal(1, service.Revision);
            Assert.Equal(1, languageChanges);
            Assert.Contains(nameof(LocalizationService.LanguageOptions), changedProperties);
            Assert.Contains(nameof(LocalizationService.Revision), changedProperties);
            Assert.Contains("Item[]", changedProperties);
            Assert.Equal("版本 1.2.3 可用——请使用横幅进行安装。", service.Format("Update_Available", "1.2.3"));

            service.Apply(AppLanguage.English);
            Assert.Equal("Settings", service["Settings_Title"]);
            Assert.Equal("Follow system", service.LanguageOptions[0].DisplayName);
            Assert.Equal(2, service.Revision);
            Assert.Equal(2, languageChanges);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.DefaultThreadCurrentUICulture = previousDefaultUi;
            CultureInfo.DefaultThreadCurrentCulture = previousDefaultCulture;
        }
    }

    [Fact]
    public void UnknownKey_IsReturnedUnchanged()
    {
        var previousUi = CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentCulture;
        var previousDefaultUi = CultureInfo.DefaultThreadCurrentUICulture;
        var previousDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        try
        {
            var service = new LocalizationService(CultureInfo.GetCultureInfo("en-US"));
            service.Apply(AppLanguage.SimplifiedChinese);
            Assert.Equal("not-a-real-key", service.Get("not-a-real-key"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.DefaultThreadCurrentUICulture = previousDefaultUi;
            CultureInfo.DefaultThreadCurrentCulture = previousDefaultCulture;
        }
    }

    [Fact]
    public void AppSettings_DefaultsToFollowSystem_AndRoundTripsExplicitChoice()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };

        Assert.Equal(AppLanguage.System, new AppSettings().Language);
        Assert.Equal(AppLanguage.System, JsonSerializer.Deserialize<AppSettings>("{}", options)!.Language);

        var settings = new AppSettings { Language = AppLanguage.SimplifiedChinese };
        settings.Migrate(); // a usable default server so computed getters can serialize
        var serialized = JsonSerializer.Serialize(settings, options);
        Assert.Contains("\"SimplifiedChinese\"", serialized);
        Assert.Equal(AppLanguage.SimplifiedChinese,
            JsonSerializer.Deserialize<AppSettings>(serialized, options)!.Language);
    }

    private static string Placeholders(string value) =>
        string.Join(",", System.Text.RegularExpressions.Regex.Matches(value, @"\{(\d+)(?:[^}]*)\}")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .Order());
}
