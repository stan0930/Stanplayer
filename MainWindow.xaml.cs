using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Microsoft.Win32;
using VlcMediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Play;

public partial class MainWindow : Window
{
    private static readonly Geometry PlayGlyph = Geometry.Parse("M4,1 L19,10 L4,19 Z");
    private static readonly Geometry PauseGlyph = Geometry.Parse("M3,1 H8 V19 H3 Z M12,1 H17 V19 H12 Z");
    private static readonly Geometry VolumeGlyph = Geometry.Parse(
        "M1,7 H5 L10,3 V17 L5,13 H1 Z M13,6 Q18,10 13,14 L12,12.5 Q15.5,10 12,7.5 Z M16,3 Q24,10 16,17 L15,15.5 Q21,10 15,4.5 Z");
    private static readonly Geometry MutedGlyph = Geometry.Parse(
        "M1,7 H5 L10,3 V17 L5,13 H1 Z M13,6 L16,9 L19,6 L20,7 L17,10 L20,13 L19,14 L16,11 L13,14 L12,13 L15,10 L12,7 Z");
    private static readonly Geometry EnterFullScreenGlyph = Geometry.Parse(
        "M0,0 H7 V3 H3 V7 H0 Z M13,0 H20 V7 H17 V3 H13 Z M20,13 V20 H13 V17 H17 V13 Z M7,20 H0 V13 H3 V17 H7 Z");
    private static readonly Geometry ExitFullScreenGlyph = Geometry.Parse(
        "M4,0 H7 V7 H0 V4 H4 Z M13,0 H16 V4 H20 V7 H13 Z M20,13 V16 H16 V20 H13 V13 Z M7,13 V20 H4 V16 H0 V13 Z");

    private readonly LibVLC libVlc;
    private readonly VlcMediaPlayer player;
    private readonly FrameExtractor frameExtractor = new();
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly DispatcherTimer clickTimer = new();
    private readonly Dictionary<long, BitmapSource> previewCache = new();
    private readonly Queue<long> previewCacheOrder = new();
    private CancellationTokenSource? previewCancellation;
    private string? currentPath;
    private long previewKey = -1;
    private bool scrubbing;
    private long scrubTime;
    private bool fullScreen;
    private bool ended;
    private bool playbackStarted;
    private DateTime openDeadline;
    private long? seekAfterOpening;
    private WindowState previousWindowState;
    private Rect previousWindowBounds;
    private Point? lastPointer;

    public MainWindow()
    {
        InitializeComponent();
        Core.Initialize();
        libVlc = new LibVLC("--no-video-title-show");
        player = new VlcMediaPlayer(libVlc)
        {
            EnableMouseInput = false,
            EnableKeyInput = false
        };
        Video.MediaPlayer = player;
        refreshTimer.Tick += (_, _) => RefreshControls();
        hideTimer.Tick += (_, _) => HideControlsWhenIdle();
        clickTimer.Interval = TimeSpan.FromMilliseconds(NativeMethods.GetDoubleClickTime());
        clickTimer.Tick += (_, _) =>
        {
            clickTimer.Stop();
            TogglePlayback();
        };
        refreshTimer.Start();
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开本地视频",
            Filter = "常见视频|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.m4v;*.wmv;*.ts;*.m2ts;*.mpg;*.mpeg;*.flv;*.3gp;*.ogv|所有文件|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            OpenVideo(dialog.FileName);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = GetDroppedFile(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (GetDroppedFile(e) is string path)
            OpenVideo(path);
        e.Handled = true;
    }

    private static string? GetDroppedFile(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files ? files.FirstOrDefault(File.Exists) : null;

    private void OpenVideo(string path, long? startTime = null)
    {
        clickTimer.Stop();
        HidePreview();
        if (Timeline.IsMouseCaptured)
            Timeline.ReleaseMouseCapture();
        previewCache.Clear();
        previewCacheOrder.Clear();
        if (currentPath is not null || player.State == VLCState.Error)
            player.Stop();

        currentPath = path;
        ended = false;
        playbackStarted = false;
        openDeadline = DateTime.UtcNow.AddSeconds(6);
        seekAfterOpening = startTime;
        lastPointer = null;
        using var media = new Media(libVlc, path, FromType.FromPath);
        if (!player.Play(media))
        {
            ShowPlaybackError();
            return;
        }

        player.Volume = (int)VolumeSlider.Value;
        FileNameText.Text = Path.GetFileName(path);
        FileNameText.ToolTip = path;
        EmptyState.Visibility = Visibility.Collapsed;
        Overlay.Focus();
        RevealControls();
        RefreshControls();
    }

    private void ShowPlaybackError()
    {
        currentPath = null;
        FileNameText.Text = "";
        FileNameText.ToolTip = null;
        HidePreview();
        hideTimer.Stop();
        EmptyState.Visibility = Visibility.Visible;
        ControlBar.Visibility = Visibility.Collapsed;
        Overlay.Cursor = Cursors.Arrow;
        StatusTitle.Text = "无法播放这个文件";
        StatusDescription.Text = "请确认文件可以读取，或拖入另一个视频。";
    }

    private void RefreshControls()
    {
        if (currentPath is null)
            return;

        var state = player.State;
        if (state is VLCState.Playing or VLCState.Paused)
            playbackStarted = true;
        if (state == VLCState.Error || (!playbackStarted && DateTime.UtcNow >= openDeadline))
        {
            ShowPlaybackError();
            return;
        }

        bool playing = state == VLCState.Playing;
        if (playing && player.IsSeekable && seekAfterOpening is long startTime)
        {
            seekAfterOpening = null;
            SeekTo(startTime);
        }

        if (state == VLCState.Ended && !ended)
        {
            ended = true;
            RevealControls();
        }

        if (state == VLCState.Paused && ControlBar.Visibility != Visibility.Visible)
            RevealControls();
        PlayIcon.Data = playing ? PauseGlyph : PlayGlyph;
        AutomationProperties.SetName(PlayButton, playing ? "暂停" : "播放");
        bool muted = player.Mute || VolumeSlider.Value == 0;
        VolumeIcon.Data = muted ? MutedGlyph : VolumeGlyph;
        AutomationProperties.SetName(MuteButton, muted ? "取消静音" : "静音");
        SpeedButton.Content = $"{player.Rate:0.##}×";

        long length = Math.Max(0, player.Length);
        long time = scrubbing ? scrubTime : ended ? length : Math.Max(0, player.Time);
        TimeText.Text = $"{FormatTime(time)} / {FormatTime(length)}";
        Timeline.Cursor = player.IsSeekable && length > 0 ? Cursors.Hand : Cursors.Arrow;
        PlayedTrack.Width = length > 0 ? Timeline.ActualWidth * Math.Clamp((double)time / length, 0, 1) : 0;
        Canvas.SetLeft(SeekDot, PlayedTrack.Width - SeekDot.Width / 2);
    }

    private void OnPlayClick(object sender, RoutedEventArgs e) => TogglePlayback();

    private void TogglePlayback()
    {
        if (currentPath is null)
            return;
        if (ended || player.State == VLCState.Ended)
        {
            OpenVideo(currentPath);
        }
        else
        {
            player.SetPause(player.IsPlaying);
            RevealControls();
            RefreshControls();
        }
    }

    private void OnVideoClick(object sender, MouseButtonEventArgs e)
    {
        if (currentPath is null)
            return;

        Overlay.Focus();
        RevealControls();
        clickTimer.Stop();
        if (e.ClickCount == 2)
            ToggleFullScreen();
        else if (e.ClickCount == 1)
            clickTimer.Start();
        e.Handled = true;
    }

    private void OnPlayerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OnOpenClick(sender, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && fullScreen && !scrubbing)
        {
            ToggleFullScreen();
            e.Handled = true;
            return;
        }

        if (currentPath is null || Keyboard.Modifiers != ModifierKeys.None)
            return;

        switch (e.Key)
        {
            case Key.Space when e.OriginalSource is Button:
                return;
            case Key.Space:
            case Key.K:
                if (!e.IsRepeat)
                    TogglePlayback();
                break;
            case Key.Left:
                SeekBy(-5000);
                break;
            case Key.Right:
                SeekBy(5000);
                break;
            case Key.J:
                SeekBy(-10000);
                break;
            case Key.L:
                SeekBy(10000);
                break;
            case Key.Up:
                VolumeSlider.Value += 5;
                break;
            case Key.Down:
                VolumeSlider.Value -= 5;
                break;
            case Key.M:
                if (!e.IsRepeat)
                    ToggleMute();
                break;
            case Key.F:
                if (!e.IsRepeat)
                    ToggleFullScreen();
                break;
            case Key.Escape when scrubbing:
                Timeline.ReleaseMouseCapture();
                break;
            default:
                return;
        }
        RevealControls();
        e.Handled = true;
    }

    private void SeekBy(long milliseconds) =>
        SeekTo(Math.Max(0, ended ? player.Length : player.Time) + milliseconds);

    private void SeekTo(long milliseconds)
    {
        long length = player.Length;
        if (length <= 0 || !player.IsSeekable || currentPath is null)
            return;

        long time = Math.Clamp(milliseconds, 0, length - 1);
        if (ended || player.State == VLCState.Ended)
            OpenVideo(currentPath, time);
        else
            player.Time = time;
    }

    private void OnTimelineDown(object sender, MouseButtonEventArgs e)
    {
        if (!Timeline.CaptureMouse())
            return;
        if (!UpdateTimelinePreview(e.GetPosition(Timeline).X, out scrubTime))
        {
            Timeline.ReleaseMouseCapture();
            return;
        }
        Overlay.Focus();
        scrubbing = true;
        RefreshControls();
        e.Handled = true;
    }

    private void OnTimelineMove(object sender, MouseEventArgs e)
    {
        if (!UpdateTimelinePreview(e.GetPosition(Timeline).X, out long time) || !scrubbing)
            return;
        scrubTime = time;
        RefreshControls();
    }

    private void OnTimelineUp(object sender, MouseButtonEventArgs e)
    {
        if (!scrubbing)
            return;
        bool canSeek = UpdateTimelinePreview(e.GetPosition(Timeline).X, out long time);
        scrubbing = false;
        Timeline.ReleaseMouseCapture();
        if (canSeek)
            SeekTo(time);
        if (!Timeline.IsMouseOver)
            HidePreview();
        RefreshControls();
        e.Handled = true;
    }

    private void OnTimelineLeave(object sender, MouseEventArgs e)
    {
        if (!scrubbing)
            HidePreview();
    }

    private void OnTimelineCaptureLost(object sender, MouseEventArgs e)
    {
        if (!scrubbing)
            return;
        scrubbing = false;
        HidePreview();
        RefreshControls();
    }

    private bool UpdateTimelinePreview(double x, out long time)
    {
        time = 0;
        long length = player.Length;
        if (currentPath is null || length <= 0 || !player.IsSeekable || Timeline.ActualWidth <= 0)
            return false;

        x = Math.Clamp(x, 0, Timeline.ActualWidth);
        time = (long)(x / Timeline.ActualWidth * length);
        HoverTrack.Width = x;
        SeekDot.Visibility = Visibility.Visible;
        PreviewTime.Text = FormatTime(time);
        double playerX = Timeline.TranslatePoint(new Point(x, 0), PreviewLayer).X;
        Canvas.SetLeft(PreviewCard, Math.Clamp(playerX - PreviewCard.Width / 2,
            8, Math.Max(8, PreviewLayer.ActualWidth - PreviewCard.Width - 8)));
        PreviewCard.Visibility = Visibility.Visible;

        long frameTime = Math.Min(time, Math.Max(0, length - 1));
        if (previewKey == frameTime)
            return true;

        CancelPreview();
        previewKey = frameTime;
        PreviewImage.Source = null;
        PreviewUnavailable.Visibility = frameExtractor.IsAvailable ? Visibility.Collapsed : Visibility.Visible;
        if (previewCache.TryGetValue(frameTime, out var cached))
            PreviewImage.Source = cached;
        else if (frameExtractor.IsAvailable)
            _ = LoadPreviewAsync(currentPath, frameTime, length);
        return true;
    }

    private async Task LoadPreviewAsync(string path, long time, long length)
    {
        using var cancellation = new CancellationTokenSource();
        previewCancellation = cancellation;
        try
        {
            await Task.Delay(90, cancellation.Token);
            BitmapSource? frame = await frameExtractor.ReadAsync(path, time, cancellation.Token);
            if (frame is null && time > 0 && length - time < 1000)
                frame = await frameExtractor.ReadAsync(path, Math.Max(0, length - 1000), cancellation.Token);
            if (cancellation.IsCancellationRequested)
                return;
            if (frame is null)
            {
                PreviewUnavailable.Visibility = Visibility.Visible;
                return;
            }

            const int cacheCapacity = 96;
            if (previewCache.Count >= cacheCapacity)
                previewCache.Remove(previewCacheOrder.Dequeue());
            previewCache.Add(time, frame);
            previewCacheOrder.Enqueue(time);
            PreviewImage.Source = frame;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or
                                   NotSupportedException or FileFormatException)
        {
            if (!cancellation.IsCancellationRequested)
                PreviewUnavailable.Visibility = Visibility.Visible;
        }
        finally
        {
            if (previewCancellation == cancellation)
                previewCancellation = null;
        }
    }

    private void CancelPreview()
    {
        previewCancellation?.Cancel();
        previewCancellation = null;
    }

    private void HidePreview()
    {
        CancelPreview();
        previewKey = -1;
        PreviewCard.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        HoverTrack.Width = 0;
        SeekDot.Visibility = Visibility.Collapsed;
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (player is null)
            return;
        player.Volume = (int)e.NewValue;
        if (player.Mute && e.NewValue > 0)
            player.Mute = false;
        RevealControls();
        RefreshControls();
    }

    private void OnMuteClick(object sender, RoutedEventArgs e) => ToggleMute();

    private void ToggleMute()
    {
        if (VolumeSlider.Value == 0)
            VolumeSlider.Value = 50;
        else
            player.Mute = !player.Mute;
        RevealControls();
        RefreshControls();
    }

    private void OnSpeedClick(object sender, RoutedEventArgs e)
    {
        var menu = SpeedButton.ContextMenu;
        foreach (MenuItem item in menu.Items)
            item.IsChecked = Math.Abs(player.Rate - float.Parse((string)item.Tag, CultureInfo.InvariantCulture)) < 0.01;
        menu.PlacementTarget = SpeedButton;
        menu.IsOpen = true;
        RevealControls();
    }

    private void OnSpeedMenuClosed(object sender, RoutedEventArgs e) => RevealControls();

    private void OnRateClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string value } ||
            !float.TryParse(value, CultureInfo.InvariantCulture, out float rate))
            return;
        player.SetRate(rate);
        RefreshControls();
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(Overlay);
        if (point == lastPointer)
            return;
        lastPointer = point;
        RevealControls();
    }

    private void OnPointerLeave(object sender, MouseEventArgs e) => lastPointer = null;

    private void RevealControls()
    {
        if (currentPath is null)
            return;
        ControlBar.Visibility = Visibility.Visible;
        Overlay.Cursor = Cursors.Arrow;
        hideTimer.Stop();
        hideTimer.Start();
    }

    private void HideControlsWhenIdle()
    {
        if (!player.IsPlaying)
        {
            hideTimer.Stop();
            return;
        }
        if (ControlBar.IsMouseOver || scrubbing || SpeedButton.ContextMenu.IsOpen)
            return;

        hideTimer.Stop();
        HidePreview();
        ControlBar.Visibility = Visibility.Collapsed;
        Overlay.Cursor = Cursors.None;
    }

    private void OnFullScreenClick(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        fullScreen = !fullScreen;
        if (fullScreen)
        {
            previousWindowState = WindowState;
            previousWindowBounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, ActualWidth, ActualHeight)
                : RestoreBounds;
            nint handle = new WindowInteropHelper(this).Handle;
            nint monitor = NativeMethods.MonitorFromWindow(handle, 2);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            TitleBar.Visibility = Visibility.Collapsed;
            if (!NativeMethods.TryFillMonitor(handle, monitor))
                WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            TitleBar.Visibility = Visibility.Visible;
            Left = previousWindowBounds.Left;
            Top = previousWindowBounds.Top;
            Width = previousWindowBounds.Width;
            Height = previousWindowBounds.Height;
            WindowState = previousWindowState;
        }

        FullScreenIcon.Data = fullScreen ? ExitFullScreenGlyph : EnterFullScreenGlyph;
        string description = fullScreen ? "退出全屏 (F 或 Esc)" : "全屏 (F)";
        FullScreenButton.ToolTip = description;
        AutomationProperties.SetName(FullScreenButton, description);
        HidePreview();
        Overlay.Focus();
        RevealControls();
    }

    private static string FormatTime(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(milliseconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    protected override void OnClosed(EventArgs e)
    {
        refreshTimer.Stop();
        hideTimer.Stop();
        clickTimer.Stop();
        CancelPreview();
        player.Stop();
        Video.Dispose();
        player.Dispose();
        libVlc.Dispose();
        base.OnClosed(e);
    }
}
