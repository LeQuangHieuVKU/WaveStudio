using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Views;

public partial class ProjectHubView : UserControl
{
    public ProjectHubView()
    {
        InitializeComponent();
    }

    private void OnProjectCardClick(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ProjectCardViewModel card } &&
            DataContext is MainWindowViewModel mainVm)
        {
            _ = mainVm.Hub.OpenProjectCommand.ExecuteAsync(card);
        }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase)
            {
                return true;
            }
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }
}
