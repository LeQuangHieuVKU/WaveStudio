using System.Windows;
using WaveStudio.Core.Abstractions;

namespace WaveStudio.App.Services;

public sealed class ThemeService : IThemeService
{
    private const string DarkTokensUri = "Themes/Tokens.Dark.xaml";
    private const string LightTokensUri = "Themes/Tokens.Light.xaml";

    public AppTheme CurrentTheme { get; private set; } = AppTheme.Dark;

    public event EventHandler<AppTheme>? ThemeChanged;

    public void ApplyTheme(AppTheme theme) => ApplyTheme(theme, Application.Current?.MainWindow);

    public void ApplyTheme(AppTheme theme, Window? window)
    {
        CurrentTheme = theme;

        Application? app = Application.Current;
        if (app is not null)
        {
            string targetUri = theme == AppTheme.Light ? LightTokensUri : DarkTokensUri;
            ResourceDictionary replacement = new()
            {
                Source = new Uri(targetUri, UriKind.Relative)
            };

            IList<ResourceDictionary> merged = app.Resources.MergedDictionaries;
            int existingIndex = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                string? source = merged[i].Source?.OriginalString;
                if (source is not null &&
                    (source.EndsWith(DarkTokensUri, StringComparison.OrdinalIgnoreCase) ||
                     source.EndsWith(LightTokensUri, StringComparison.OrdinalIgnoreCase)))
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                merged[existingIndex] = replacement;
            }
            else
            {
                merged.Insert(0, replacement);
            }

            bool isDark = theme == AppTheme.Dark;
            if (window is not null)
            {
                DwmTitleBarHelper.ApplyTitleBarTheme(window, isDark);
            }

            foreach (Window openWindow in app.Windows)
            {
                DwmTitleBarHelper.ApplyTitleBarTheme(openWindow, isDark);
            }
        }

        ThemeChanged?.Invoke(this, theme);
    }
}
