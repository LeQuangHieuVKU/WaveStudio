using WaveStudio.Core.Abstractions;

namespace WaveStudio.ViewModels.Services;

public interface IThemeController
{
    AppTheme CurrentTheme { get; }
    void ApplyTheme(AppTheme theme);
}
