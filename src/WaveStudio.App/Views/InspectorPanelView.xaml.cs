using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Views;

public partial class InspectorPanelView : UserControl
{
    public InspectorPanelView()
    {
        InitializeComponent();
    }

    private StudioWorkspaceViewModel? Workspace => DataContext as StudioWorkspaceViewModel;
    private InspectorShellViewModel? Inspector => Workspace?.Inspector;

    private void OnProjectNameLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitProjectName();
    private void OnTrackNameLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitTrackName();
    private void OnTransformPreviewChanged(object? sender, double e) => Workspace?.PreviewTransformSlidersLive();
    private void OnTransformCommitted(object? sender, double e) => Workspace?.CommitTransformFromInspector();
    private void OnImageFilterCommitted(object? sender, double e) => Inspector?.CommitImageFilter();
    private void OnImageFilterColorCommitted(object? sender, string hex) => Inspector?.CommitImageFilter();
    private void OnImageFilterLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitImageFilter();
    private void OnAudioModulationCommitted(object? sender, double e) => Inspector?.CommitAudioModulation();
    private void OnPlaybackSpeedCommitted(object? sender, double e) => Inspector?.CommitPlaybackSpeed();
    private void OnVideoAudioCommitted(object? sender, double e) => Inspector?.CommitVideoAudio();
    private void OnVisualizerCommitted(object? sender, double e) => Inspector?.CommitVisualizerProperties();
    private void OnVisualizerColorCommitted(object? sender, string hex) => Inspector?.CommitVisualizerProperties();
    private void OnVisualizerLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitVisualizerProperties();
    private void OnEffectCommitted(object? sender, double e) => Inspector?.CommitEffectProperties();
    private void OnEffectColorCommitted(object? sender, string hex) => Inspector?.CommitEffectProperties();
    private void OnEffectLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitEffectProperties();
    private void OnTextCommitted(object? sender, double e) => Inspector?.CommitTextProperties();
    private void OnTextColorCommitted(object? sender, string hex) => Inspector?.CommitTextProperties();
    private void OnTextLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitTextProperties();
    private void OnBezierCurveCommitted(object sender, RoutedEventArgs e) => Inspector?.Animation.CommitEasing();
}
