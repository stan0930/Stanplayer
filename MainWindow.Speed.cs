using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LibVLCSharp.Shared;

namespace Play;

public partial class MainWindow
{
    private readonly DispatcherTimer speedTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private float? pendingSpeed;
    private bool syncingSpeed;
    private bool restoringNormalSpeed;

    private void OnSpeedSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (settingsPage == SettingsPage.Speed && !syncingSpeed)
            ChangePlaybackSpeed(e.NewValue);
    }

    private void OnSpeedDragStart(object sender, MouseButtonEventArgs e)
    {
        if (!SpeedSlider.CaptureMouse())
            return;
        SpeedSlider.Focus();
        UpdateDraggedSpeed(e);
        e.Handled = true;
    }

    private void OnSpeedDragMove(object sender, MouseEventArgs e)
    {
        if (SpeedSlider.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            UpdateDraggedSpeed(e);
    }

    private void OnSpeedDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (!SpeedSlider.IsMouseCaptured)
            return;
        UpdateDraggedSpeed(e);
        SpeedSlider.ReleaseMouseCapture();
        ApplyPendingSpeed();
        e.Handled = true;
    }

    private void UpdateDraggedSpeed(MouseEventArgs e)
    {
        if (SpeedSlider.Template.FindName("PART_Track", SpeedSlider) is not Track track)
            return;

        double thumbWidth = track.Thumb.ActualWidth;
        double usableWidth = track.ActualWidth - thumbWidth;
        if (usableWidth <= 0)
            return;

        double position = Math.Clamp((e.GetPosition(track).X - thumbWidth / 2) / usableWidth, 0, 1);
        ChangePlaybackSpeed(SpeedSlider.Minimum + position * (SpeedSlider.Maximum - SpeedSlider.Minimum));
    }

    private void OnDecreaseSpeed(object sender, RoutedEventArgs e) =>
        ChangePlaybackSpeed(SpeedSlider.Value - SpeedSlider.SmallChange);

    private void OnIncreaseSpeed(object sender, RoutedEventArgs e) =>
        ChangePlaybackSpeed(SpeedSlider.Value + SpeedSlider.SmallChange);

    private void OnSpeedPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton preset)
            ChangePlaybackSpeed(PresetRate(preset));
    }

    private void ChangePlaybackSpeed(double rate)
    {
        float speed = (float)Math.Clamp(Math.Round(rate * 20) / 20, SpeedSlider.Minimum, SpeedSlider.Maximum);
        pendingSpeed = speed;
        SyncSpeedControls(speed);
        speedTimer.Stop();
        speedTimer.Start();
        RevealControls();
    }

    private void ApplyPendingSpeed()
    {
        speedTimer.Stop();
        if (pendingSpeed is not float speed)
            return;

        if (SpeedSlider.IsMouseCaptured || restoringNormalSpeed)
        {
            speedTimer.Start();
            return;
        }

        pendingSpeed = null;
        if (Math.Abs(player.Rate - speed) < 0.001f)
            return;

        if (speed == 1 && player.IsSeekable && player.State is VLCState.Playing or VLCState.Paused &&
            currentPath is string path)
            RestoreNormalSpeed(path);
        else
            player.SetRate(speed);

        SyncSpeedControls(player.Rate);
    }

    private void RestoreNormalSpeed(string path)
    {
        // LibVLC 3 can leave the audio stream out of sync after a live rate change.
        // Stop the input to rebuild its audio output, keeping the same video and controls.
        bool paused = player.State == VLCState.Paused;
        bool muted = player.Mute;
        seekAfterOpening = Math.Max(0, player.Time);
        playbackStarted = false;
        openDeadline = DateTime.UtcNow.AddSeconds(6);
        restoringNormalSpeed = true;

        player.Stop();
        videoSurface.Clear(keepPicture: true);
        player.SetRate(1);
        using var media = CreateMedia(path);
        if (paused)
            media.AddOption(":start-paused");
        if (!player.Play(media))
        {
            ShowPlaybackError();
            return;
        }
        player.Volume = (int)VolumeSlider.Value;
        player.Mute = muted;
    }

    private void CancelSpeedChange()
    {
        speedTimer.Stop();
        pendingSpeed = null;
        restoringNormalSpeed = false;
    }

    private void SyncSpeedControls(double rate)
    {
        syncingSpeed = true;
        if (Math.Abs(SpeedSlider.Value - rate) > 0.001)
            SpeedSlider.Value = rate;
        syncingSpeed = false;
        SpeedValueText.Text = $"{rate:0.00}×";
        DecreaseSpeedButton.IsEnabled = rate > SpeedSlider.Minimum + 0.001;
        IncreaseSpeedButton.IsEnabled = rate < SpeedSlider.Maximum - 0.001;
        foreach (ToggleButton preset in SpeedPresets.Children)
            preset.IsChecked = Math.Abs(PresetRate(preset) - rate) < 0.001;
    }

    private static double PresetRate(ToggleButton preset) =>
        double.Parse((string)preset.Tag, CultureInfo.InvariantCulture);
}
