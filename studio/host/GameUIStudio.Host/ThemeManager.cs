using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Application = System.Windows.Application;

namespace GameUIStudio.Host;

public enum EffectiveTheme
{
    Light,
    Dark,
}

public static class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static bool _initialized;

    public static AppThemePreference Preference { get; private set; } = AppThemePreference.System;
    public static EffectiveTheme EffectiveTheme { get; private set; } = EffectiveTheme.Light;
    public static bool IsDark => EffectiveTheme == EffectiveTheme.Dark;

    public static event EventHandler? ThemeChanged;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
    }

    public static void Shutdown()
    {
        if (!_initialized) return;
        _initialized = false;
        SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
    }

    public static void Apply(AppThemePreference preference)
    {
        Preference = preference;
        EffectiveTheme = Resolve(preference, SystemUsesLightTheme());
        ApplyDictionary(EffectiveTheme);
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static EffectiveTheme Resolve(AppThemePreference preference, bool systemUsesLightTheme)
    {
        return preference switch
        {
            AppThemePreference.Light => EffectiveTheme.Light,
            AppThemePreference.Dark => EffectiveTheme.Dark,
            _ => systemUsesLightTheme ? EffectiveTheme.Light : EffectiveTheme.Dark,
        };
    }

    public static SolidColorBrush GetBrush(string key)
    {
        return (SolidColorBrush)Application.Current.FindResource(key);
    }

    public static System.Windows.Media.Color GetColor(string key) => GetBrush(key).Color;

    private static void ApplyDictionary(EffectiveTheme theme)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var source = theme == EffectiveTheme.Dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml";
        var replacement = new ResourceDictionary { Source = new Uri(source, UriKind.Relative) };
        var existing = dictionaries
            .Select((dictionary, index) => (dictionary, index))
            .FirstOrDefault(item => item.dictionary.Source?.OriginalString.Contains("Theme.xaml", StringComparison.OrdinalIgnoreCase) == true);
        if (existing.dictionary is not null)
            dictionaries[existing.index] = replacement;
        else
            dictionaries.Insert(0, replacement);
    }

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch
        {
            return true;
        }
    }

    private static void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Preference != AppThemePreference.System) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess())
            Apply(AppThemePreference.System);
        else
            dispatcher.BeginInvoke(() => Apply(AppThemePreference.System));
    }
}