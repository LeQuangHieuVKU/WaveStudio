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

    private InspectorShellViewModel? Inspector => (DataContext as StudioWorkspaceViewModel)?.Inspector;

    private void OnProjectNameLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitProjectName();
    private void OnTransformCommitted(object? sender, double e) => Inspector?.CommitTransform();
    private void OnPlaybackSpeedCommitted(object? sender, double e) => Inspector?.CommitPlaybackSpeed();
    private void OnVideoAudioCommitted(object? sender, double e) => Inspector?.CommitVideoAudio();
    private void OnVisualizerCommitted(object? sender, double e) => Inspector?.CommitVisualizerProperties();
    private void OnVisualizerLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitVisualizerProperties();
    private void OnEffectCommitted(object? sender, double e) => Inspector?.CommitEffectProperties();
    private void OnEffectLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitEffectProperties();
    private void OnTextCommitted(object? sender, double e) => Inspector?.CommitTextProperties();
    private void OnTextLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Inspector?.CommitTextProperties();
}
