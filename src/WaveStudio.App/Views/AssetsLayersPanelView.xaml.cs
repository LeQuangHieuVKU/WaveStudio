using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Views;

/// <summary>
/// ToggleButton whose IsChecked state is driven solely by a OneWay ViewModel binding
/// updated by its Command, avoiding local-value overwrites or double-toggles.
/// </summary>
public sealed class CommandDrivenToggleButton : ToggleButton
{
    protected override void OnToggle()
    {
        // Intentionally no-op: ViewModel Command mutates the bound property.
    }
}

public partial class AssetsLayersPanelView : UserControl
{
    public const string AssetDragDataFormat = "WaveStudio.MediaAsset";
    private Point? _dragStartPoint;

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
            await ws.Assets.ImportFilesAsync(files, addToTimeline: true);
            e.Handled = true;
        }
    }

    private void OnAssetItemMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStartPoint = null;
            return;
        }

        DependencyObject? src = e.OriginalSource as DependencyObject;
        while (src is not null)
        {
            if (src is ButtonBase)
            {
                _dragStartPoint = null;
                return;
            }
            src = VisualTreeHelper.GetParent(src);
        }

        Point pos = e.GetPosition(this);
        if (_dragStartPoint is null)
        {
            _dragStartPoint = pos;
            return;
        }

        Vector delta = pos - _dragStartPoint.Value;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: AssetRowViewModel row })
        {
            _dragStartPoint = null;
            DataObject data = new(AssetDragDataFormat, row.Asset);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy);
        }
    }

    private void OnClearPresetSearchClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is StudioWorkspaceViewModel ws)
        {
            ws.PresetSearchQuery = string.Empty;
        }
    }

    private void OnClearAssetSearchClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is StudioWorkspaceViewModel ws)
        {
            ws.Assets.SearchQuery = string.Empty;
        }
    }
}
