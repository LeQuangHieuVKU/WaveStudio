using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.Core.Models;

namespace WaveStudio.App.Controls;

public partial class TrackHeaderRowControl : UserControl
{
    public static readonly DependencyProperty TrackNumberProperty = DependencyProperty.Register(
        nameof(TrackNumber), typeof(int), typeof(TrackHeaderRowControl), new PropertyMetadata(0));

    public static readonly DependencyProperty TrackNameProperty = DependencyProperty.Register(
        nameof(TrackName), typeof(string), typeof(TrackHeaderRowControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty TrackTypeProperty = DependencyProperty.Register(
        nameof(TrackType), typeof(TrackType), typeof(TrackHeaderRowControl),
        new PropertyMetadata(TrackType.Image, OnTrackTypeChanged));

    public static readonly DependencyProperty IsTrackSelectedProperty = DependencyProperty.Register(
        nameof(IsTrackSelected), typeof(bool), typeof(TrackHeaderRowControl), new PropertyMetadata(false));

    public static readonly DependencyProperty HasFxBadgeProperty = DependencyProperty.Register(
        nameof(HasFxBadge), typeof(bool), typeof(TrackHeaderRowControl), new PropertyMetadata(false));

    public static readonly DependencyProperty IsTrackVisibleProperty = DependencyProperty.Register(
        nameof(IsTrackVisible), typeof(bool), typeof(TrackHeaderRowControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsTrackMutedProperty = DependencyProperty.Register(
        nameof(IsTrackMuted), typeof(bool), typeof(TrackHeaderRowControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsTrackLockedProperty = DependencyProperty.Register(
        nameof(IsTrackLocked), typeof(bool), typeof(TrackHeaderRowControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsTargetedBySelectedEffectProperty = DependencyProperty.Register(
        nameof(IsTargetedBySelectedEffect), typeof(bool), typeof(TrackHeaderRowControl), new PropertyMetadata(false));

    public static readonly DependencyProperty MoveUpCommandProperty = DependencyProperty.Register(
        nameof(MoveUpCommand), typeof(ICommand), typeof(TrackHeaderRowControl), new PropertyMetadata(null));

    public static readonly DependencyProperty MoveDownCommandProperty = DependencyProperty.Register(
        nameof(MoveDownCommand), typeof(ICommand), typeof(TrackHeaderRowControl), new PropertyMetadata(null));

    public static readonly DependencyProperty SelectCommandProperty = DependencyProperty.Register(
        nameof(SelectCommand), typeof(ICommand), typeof(TrackHeaderRowControl), new PropertyMetadata(null));

    public static readonly DependencyProperty DeleteCommandProperty = DependencyProperty.Register(
        nameof(DeleteCommand), typeof(ICommand), typeof(TrackHeaderRowControl), new PropertyMetadata(null));

    public static readonly DependencyProperty TrackColorBrushProperty = DependencyProperty.Register(
        nameof(TrackColorBrush), typeof(Brush), typeof(TrackHeaderRowControl), new PropertyMetadata(null));

    public static readonly DependencyProperty TrackIconGeometryProperty = DependencyProperty.Register(
        nameof(TrackIconGeometry), typeof(Geometry), typeof(TrackHeaderRowControl), new PropertyMetadata(null));

    public static readonly DependencyProperty SupportsMuteProperty = DependencyProperty.Register(
        nameof(SupportsMute), typeof(bool), typeof(TrackHeaderRowControl), new PropertyMetadata(false));

    public TrackHeaderRowControl()
    {
        InitializeComponent();
        ApplyTrackTypeResources(TrackType);
    }

    public int TrackNumber
    {
        get => (int)GetValue(TrackNumberProperty);
        set => SetValue(TrackNumberProperty, value);
    }

    public string TrackName
    {
        get => (string)GetValue(TrackNameProperty);
        set => SetValue(TrackNameProperty, value);
    }

    public TrackType TrackType
    {
        get => (TrackType)GetValue(TrackTypeProperty);
        set => SetValue(TrackTypeProperty, value);
    }

    public bool IsTrackSelected
    {
        get => (bool)GetValue(IsTrackSelectedProperty);
        set => SetValue(IsTrackSelectedProperty, value);
    }

    public bool HasFxBadge
    {
        get => (bool)GetValue(HasFxBadgeProperty);
        set => SetValue(HasFxBadgeProperty, value);
    }

    public bool IsTrackVisible
    {
        get => (bool)GetValue(IsTrackVisibleProperty);
        set => SetValue(IsTrackVisibleProperty, value);
    }

    public bool IsTrackMuted
    {
        get => (bool)GetValue(IsTrackMutedProperty);
        set => SetValue(IsTrackMutedProperty, value);
    }

    public bool IsTrackLocked
    {
        get => (bool)GetValue(IsTrackLockedProperty);
        set => SetValue(IsTrackLockedProperty, value);
    }

    public bool IsTargetedBySelectedEffect
    {
        get => (bool)GetValue(IsTargetedBySelectedEffectProperty);
        set => SetValue(IsTargetedBySelectedEffectProperty, value);
    }

    public ICommand? MoveUpCommand
    {
        get => (ICommand?)GetValue(MoveUpCommandProperty);
        set => SetValue(MoveUpCommandProperty, value);
    }

    public ICommand? MoveDownCommand
    {
        get => (ICommand?)GetValue(MoveDownCommandProperty);
        set => SetValue(MoveDownCommandProperty, value);
    }

    public ICommand? SelectCommand
    {
        get => (ICommand?)GetValue(SelectCommandProperty);
        set => SetValue(SelectCommandProperty, value);
    }

    public ICommand? DeleteCommand
    {
        get => (ICommand?)GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    public Brush? TrackColorBrush
    {
        get => (Brush?)GetValue(TrackColorBrushProperty);
        private set => SetValue(TrackColorBrushProperty, value);
    }

    public Geometry? TrackIconGeometry
    {
        get => (Geometry?)GetValue(TrackIconGeometryProperty);
        private set => SetValue(TrackIconGeometryProperty, value);
    }

    public bool SupportsMute
    {
        get => (bool)GetValue(SupportsMuteProperty);
        private set => SetValue(SupportsMuteProperty, value);
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? src = e.OriginalSource as DependencyObject;
        while (src is not null)
        {
            if (src is ButtonBase)
            {
                return;
            }
            src = VisualTreeHelper.GetParent(src);
        }

        if (SelectCommand?.CanExecute(null) == true)
        {
            SelectCommand.Execute(null);
        }
    }

    private static void OnTrackTypeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TrackHeaderRowControl row && e.NewValue is TrackType trackType)
        {
            row.ApplyTrackTypeResources(trackType);
        }
    }

    private void ApplyTrackTypeResources(TrackType trackType)
    {
        (string brushKey, string iconKey) = trackType switch
        {
            TrackType.Audio => ("Track.Audio", "Icon.TrackAudio"),
            TrackType.Image => ("Track.Image", "Icon.TrackImage"),
            TrackType.Gif => ("Track.Gif", "Icon.TrackGif"),
            TrackType.Video => ("Track.Video", "Icon.TrackVideo"),
            TrackType.Visualizer => ("Track.Visualizer", "Icon.TrackVisualizer"),
            TrackType.Effect => ("Track.Effect", "Icon.TrackEffect"),
            TrackType.Text => ("Track.Text", "Icon.TrackText"),
            _ => ("Track.Image", "Icon.TrackImage")
        };

        SetResourceReference(TrackColorBrushProperty, brushKey);
        SetResourceReference(TrackIconGeometryProperty, iconKey);
        SupportsMute = trackType is TrackType.Audio or TrackType.Video;
    }
}
