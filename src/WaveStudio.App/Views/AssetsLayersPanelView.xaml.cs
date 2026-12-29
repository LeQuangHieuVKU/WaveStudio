using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Views;

public partial class AssetsLayersPanelView : UserControl
{
    public const string AssetDragDataFormat = "WaveStudio.MediaAsset";

    public AssetsLayersPanelView()
    {
        InitializeComponent();
    }

    private async void OnAssetsDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not StudioWorkspaceViewModel ws)
        {
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            await ws.Assets.ImportFilesAsync(files);
            e.Handled = true;
        }
    }

    private void OnAssetItemMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed &&
            sender is FrameworkElement { DataContext: AssetRowViewModel row })
        {
            DataObject data = new(AssetDragDataFormat, row.Asset);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy);
        }
    }
}
