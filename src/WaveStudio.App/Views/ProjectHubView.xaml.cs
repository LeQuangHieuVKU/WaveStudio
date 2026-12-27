using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        if (sender is FrameworkElement { DataContext: ProjectCardViewModel card } &&
            DataContext is MainWindowViewModel mainVm)
        {
            _ = mainVm.Hub.OpenProjectCommand.ExecuteAsync(card);
        }
    }
}
