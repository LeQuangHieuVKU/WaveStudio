using System.Windows;
using WaveStudio.Core.Abstractions;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.App.Services;

public interface IThemeService : IThemeController
{
    event EventHandler<AppTheme>? ThemeChanged;
    void ApplyTheme(AppTheme theme, Window? window);
}
