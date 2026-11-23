using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GameUIStudio.Host;
using Xunit;

namespace GameUIStudio.Host.Tests;

public sealed class ThemeTests
{
    [Theory]
    [InlineData(AppThemePreference.System, true, EffectiveTheme.Light)]
    [InlineData(AppThemePreference.System, false, EffectiveTheme.Dark)]
    [InlineData(AppThemePreference.Light, false, EffectiveTheme.Light)]
    [InlineData(AppThemePreference.Dark, true, EffectiveTheme.Dark)]
    public void Resolve_UsesPreferenceAndSystemTheme(AppThemePreference preference, bool systemUsesLight, EffectiveTheme expected)
    {
        Assert.Equal(expected, ThemeManager.Resolve(preference, systemUsesLight));
    }

    [Fact]
    public void AllDynamicThemeKeysExistInBothPalettes()
    {
        var sourceDirectory = TestSourceDirectory();
        var hostDirectory = Path.Combine(sourceDirectory, "..", "GameUIStudio.Host");
        var mainXaml = XDocument.Load(Path.Combine(hostDirectory, "MainWindow.xaml"));
        var lightKeys = ReadBrushKeys(Path.Combine(hostDirectory, "Themes", "LightTheme.xaml"));
        var darkKeys = ReadBrushKeys(Path.Combine(hostDirectory, "Themes", "DarkTheme.xaml"));

        var dynamicKeys = mainXaml.Descendants()
            .Attributes()
            .SelectMany(attribute => Regex.Matches(attribute.Value, @"\{DynamicResource\s+([A-Za-z0-9_]+)\}")
                .Select(match => match.Groups[1].Value))
            .Distinct()
            .OrderBy(key => key)
            .ToList();

        Assert.NotEmpty(dynamicKeys);
        Assert.All(dynamicKeys, key =>
        {
            Assert.Contains(key, lightKeys);
            Assert.Contains(key, darkKeys);
        });
    }

    [Fact]
    public void ThemePreferenceSerializesAsStringAndDefaultsToSystem()
    {
        var options = new JsonSerializerOptions
        {
            Converters = { new JsonStringEnumConverter() },
        };

        var json = JsonSerializer.Serialize(new HostConfig { ThemePreference = AppThemePreference.Dark }, options);
        Assert.Contains("\"ThemePreference\":\"Dark\"", json);

        var existingConfig = JsonSerializer.Deserialize<HostConfig>("{\"ComfyUiPort\":8188}", options);
        Assert.NotNull(existingConfig);
        Assert.Equal(AppThemePreference.System, existingConfig!.ThemePreference);
    }

    private static HashSet<string> ReadBrushKeys(string path)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return XDocument.Load(path).Descendants()
            .Where(element => element.Name.LocalName == "SolidColorBrush")
            .Select(element => element.Attribute(x + "Key")?.Value)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key!)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string TestSourceDirectory([CallerFilePath] string sourcePath = "")
        => Path.GetDirectoryName(sourcePath)!;
}