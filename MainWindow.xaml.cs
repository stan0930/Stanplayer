using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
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
    private const double WindowCornerRadius = 7;

    private static readonly Geometry PlayGlyph = Geometry.Parse("M4,1 L19,10 L4,19 Z");
    private static readonly Geometry PauseGlyph = Geometry.Parse("M3,1 H8 V19 H3 Z M12,1 H17 V19 H12 Z");
    private static readonly Geometry VolumeGlyph = Geometry.Parse(
        "M1,8 H5 L11,3 V21 L5,16 H1 Z M13,8 A4,4 0 0 1 13,16 V14 A2,2 0 0 0 13,10 Z M15,4 A8,8 0 0 1 15,20 L14.5,18 A6,6 0 0 0 14.5,6 Z");
    private static readonly Geometry MutedGlyph = Geometry.Parse(
        "M1,8 H5 L11,3 V21 L5,16 H1 Z M14,8 L18,11 L21,8 L22,9.5 L19.5,12.5 L22,15.5 L21,17 L18,14 L14,17 L13,15.5 L16.5,12.5 L13,9.5 Z");
    private static readonly Geometry EnterFullScreenGlyph = Geometry.Parse(
        "M0,0 H7 V2 H2 V7 H0 Z M13,0 H20 V7 H18 V2 H13 Z M20,13 V20 H13 V18 H18 V13 Z M7,20 H0 V13 H2 V18 H7 Z");
    private static readonly Geometry ExitFullScreenGlyph = Geometry.Parse(
        "M5,0 H7 V7 H0 V5 H5 Z M13,0 H15 V5 H20 V7 H13 Z M20,13 V15 H15 V20 H13 V13 Z M7,13 V20 H5 V15 H0 V13 Z");

    private readonly LibVLC libVlc;
    private readonly VlcMediaPlayer player;
    private readonly VideoSurface videoSurface;
    private readonly FrameExtractor frameExtractor = new();
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly DispatcherTimer clickTimer = new();
    private readonly Dictionary<long, BitmapSource> previewCache = new();
    private readonly Queue<long> previewCacheOrder = new();
    private CancellationTokenSource? previewIndexCancellation;
    private PreviewIndex? previewIndex;
    private BitmapSource? exactPreview;
    private long previewLength;
    private long previewPosition = -1;
    private long lastPreviewMotion;
    private long lastExactAttempt = -1;
    private CancellationTokenSource? exactPreviewRequest;
    private string? currentPath;
    private bool scrubbing;
    private long scrubTime;
    private bool fullScreen;
    private bool ended;
    private bool playbackStarted;
    private bool videoAspectKnown;
    private bool useAvformat;
    private DateTime openDeadline;
    private long? seekAfterOpening;
    private WindowState previousWindowState;
    private Rect previousWindowBounds;
    private Point? lastPointer;

    public MainWindow()
    {
        InitializeComponent();
        Core.Initialize();
        libVlc = new LibVLC("--no-video-title-show", "--no-sub-autodetect-file",
            "--audio-resampler=speex,any", "--speex-resampler-quality=0", "--no-avcodec-corrupted", "--no-avcodec-dr",
            "--freetype-color=16777215", "--freetype-background-opacity=154",
            "--freetype-outline-thickness=1", "--freetype-shadow-opacity=160", "--sub-margin=35");
        player = new VlcMediaPlayer(libVlc)
        {
            EnableMouseInput = false,
            EnableKeyInput = false
        };
        videoSurface = new VideoSurface(VideoImage, player);
        speedTimer.Tick += (_, _) => ApplyPendingSpeed();
        refreshTimer.Tick += (_, _) => RefreshControls();
        hideTimer.Tick += (_, _) => HideControlsWhenIdle();
        clickTimer.Interval = TimeSpan.FromMilliseconds(NativeMethods.GetDoubleClickTime());
        clickTimer.Tick += (_, _) =>
        {
            clickTimer.Stop();
            TogglePlayback();
        };
        UpdateAutoPlayButton();
        StateChanged += (_, _) => UpdateWindowButtons();
        refreshTimer.Start();
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开本地视频",
            Filter = VideoFiles.OpenFilter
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

    private Media CreateMedia(string path)
    {
        var media = new Media(libVlc, path, FromType.FromPath);
        if (useAvformat)
            media.AddOption(":demux=avformat,any");
        return media;
    }

    internal async void OpenVideo(string path, long? startTime = null)
    {
        clickTimer.Stop();
        CancelSpeedChange();
        ResetPlaybackFeedback();
        HidePreview();
        if (Timeline.IsMouseCaptured)
            Timeline.ReleaseMouseCapture();
        ResetPreviewIndex();
        player.Stop();

        videoSurface.Clear();
        mediaGeneration++;
        SetSettingsPage(SettingsPage.Closed);
        ResetCaptionTracks();
        currentPath = path;
        UpdateAdjacentButtons(default);
        ended = false;
        playbackStarted = false;
        videoAspectKnown = false;
        openDeadline = DateTime.UtcNow.AddSeconds(6);
        seekAfterOpening = startTime;
        lastPointer = null;
        useAvformat = false;
        int generation = mediaGeneration;
        if (Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov" or ".3gp")
        {
            using var metadata = new Media(libVlc, path, FromType.FromPath);
            var parsed = await metadata.Parse(MediaParseOptions.ParseLocal, timeout: 1500);
            if (generation != mediaGeneration)
                return;

            // VLC's MP4 reader can repeatedly drop audio after a seek at speed.
            // Keep it for embedded subtitle tracks, which the alternative reader can mis-time.
            useAvformat = parsed == MediaParsedStatus.Done && !metadata.Tracks.Any(track => track.TrackType == TrackType.Text);
        }

        openDeadline = DateTime.UtcNow.AddSeconds(6);
        using var media = CreateMedia(path);
        if (!player.Play(media))
        {
            ShowPlaybackError();
            return;
        }

        player.Volume = (int)VolumeSlider.Value;
        FileNameText.Text = Path.GetFileName(path);
        FileNameText.ToolTip = path;
        _ = RefreshAdjacentButtonsAsync(path, mediaGeneration);
        EmptyState.Visibility = Visibility.Collapsed;
        FocusPlayback();
        RevealControls();
        RefreshControls();
    }

    private void ShowPlaybackError()
    {
        CancelSpeedChange();
        ResetPlaybackFeedback();
        mediaGeneration++;
        currentPath = null;
        UpdateAdjacentButtons(default);
        ResetPreviewIndex();
        player.Stop();
        videoSurface.Clear();
        SetSettingsPage(SettingsPage.Closed);
        ResetCaptionTracks();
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
        if ((playing || restoringNormalSpeed && state == VLCState.Paused) &&
            player.IsSeekable && seekAfterOpening is long startTime)
        {
            seekAfterOpening = null;
            SeekTo(startTime);
            if (restoringNormalSpeed)
            {
                restoringNormalSpeed = false;
                if (captionTrack >= 0 && activeCaptionText is null)
                    player.SetSpu(captionTrack);
            }
        }

        if (state is VLCState.Playing or VLCState.Paused)
        {
            RefreshVideoAspect();
            RefreshCaptionTracks();
        }

        if (state == VLCState.Ended && !ended)
        {
            ended = true;
            if (autoPlay)
                _ = PlayNextAsync(currentPath, mediaGeneration);
            RevealControls();
        }

        if (state == VLCState.Paused && ControlBar.Visibility != Visibility.Visible)
            RevealControls();
        PlayIcon.Data = playing ? PauseGlyph : PlayGlyph;
        AutomationProperties.SetName(PlayButton, playing ? "暂停" : "播放");
        bool muted = player.Mute || VolumeSlider.Value == 0;
        VolumeIcon.Data = muted ? MutedGlyph : VolumeGlyph;
        AutomationProperties.SetName(MuteButton, muted ? "取消静音" : "静音");


        RefreshTimeline();
        UpdateCaptionText();
        RefreshPreview();
    }

    private void RefreshVideoAspect()
    {
        if (videoAspectKnown || player.VideoTrack < 0)
            return;

        using var media = player.Media;
        if (media is null)
            return;

        foreach (var track in media.Tracks)
        {
            if (track.TrackType != TrackType.Video || track.Id != player.VideoTrack)
                continue;

            var video = track.Data.Video;
            if (video.SarNum > 0 && video.SarDen > 0)
            {
                double aspect = (double)video.SarNum / video.SarDen;
                if (video.Orientation is VideoOrientation.LeftTop or VideoOrientation.LeftBottom or
                    VideoOrientation.RightTop or VideoOrientation.RightBottom)
                    aspect = 1 / aspect;
                videoSurface.SetPixelAspect(aspect);
            }
            videoAspectKnown = true;
            return;
        }
    }

    private void RefreshTimeline()
    {
        long length = Math.Max(0, player.Length);
        long time = scrubbing ? scrubTime : ended ? length : Math.Max(0, player.Time);
        string label = $"{FormatTime(time)} / {FormatTime(length)}";
        if (TimeText.Text != label)
            TimeText.Text = label;
        Timeline.Cursor = player.IsSeekable && length > 0 ? Cursors.Hand : Cursors.Arrow;
        double fraction = length > 0 ? Math.Clamp((double)time / length, 0, 1) : 0;
        PlayedTrack.ScaleX = fraction;
        Canvas.SetLeft(SeekDot, Timeline.ActualWidth * fraction - SeekDot.Width / 2);
        SeekDot.Visibility = fraction > 0 || PreviewCard.IsVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTimelineSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (currentPath is not null)
            RefreshTimeline();
        if (Timeline.IsMouseOver && (scrubbing || PreviewCard.IsVisible))
            UpdateTimelinePreview(Mouse.GetPosition(Timeline).X, out _);
    }

    private void OnPlayClick(object sender, RoutedEventArgs e) => TogglePlayback();

    private void TogglePlayback()
    {
        if (currentPath is null)
            return;
        var state = player.State;
        if (ended || state == VLCState.Ended)
        {
            OpenVideo(currentPath);
            if (currentPath is not null)
                ShowPlaybackFeedback(paused: false);
        }
        else if (state is VLCState.Playing or VLCState.Paused)
        {
            bool pause = state == VLCState.Playing;
            player.SetPause(pause);
            ShowPlaybackFeedback(pause);
            RevealControls();
            RefreshControls();
        }
    }

    private void OnVideoClick(object sender, MouseButtonEventArgs e)
    {
        if (currentPath is null)
            return;

        FocusPlayback();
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
        if (e.Key == Key.Escape && settingsPage != SettingsPage.Closed)
        {
            SetSettingsPage(SettingsPage.Closed);
            FocusPlayback();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && fullScreen && !scrubbing)
        {
            ToggleFullScreen();
            e.Handled = true;
            return;
        }

        if ((SpeedSlider.IsKeyboardFocusWithin &&
             e.Key is Key.Left or Key.Right or Key.Up or Key.Down) ||
            (settingsPage != SettingsPage.Closed && e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase &&
             e.Key == Key.Space))
            return;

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
            case Key.C:
                if (!e.IsRepeat)
                    ToggleCaptions();
                break;
            case Key.P:
                if (!e.IsRepeat)
                    TogglePin();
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

    private void SeekBy(long milliseconds)
    {
        long length = player.Length;
        if (length <= 0 || !player.IsSeekable || currentPath is null)
            return;

        long position = Math.Clamp(ended ? length : player.Time, 0, length - 1);
        if (lastKeyboardSeekTarget is long previous &&
            Environment.TickCount64 - lastKeyboardSeekTime < 220 &&
            Math.Abs(previous - position) >= 1000)
            position = Math.Clamp(previous, 0, length - 1);

        long target = Math.Clamp(position + milliseconds, 0, length - 1);
        if (target == position)
            return;

        SeekTo(target);
        if (currentPath is not null)
            ShowSeekFeedback(target - position, target);
    }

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
        FocusPlayback();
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
        {
            ResetPlaybackFeedback();
            SeekTo(time);
        }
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
        HoverTrack.ScaleX = x / Timeline.ActualWidth;
        SeekDot.Visibility = Visibility.Visible;
        PreviewTime.Text = FormatTime(time);
        double playerX = Timeline.TranslatePoint(new Point(x, 0), PreviewLayer).X;
        Canvas.SetLeft(PreviewCard, Math.Clamp(playerX - PreviewCard.Width / 2,
            8, Math.Max(8, PreviewLayer.ActualWidth - PreviewCard.Width - 8)));
        if (!PreviewCard.IsVisible)
            PreviewUnavailable.Visibility = frameExtractor.IsAvailable ? Visibility.Collapsed : Visibility.Visible;
        PreviewCard.Visibility = Visibility.Visible;

        long frameTime = Math.Min(time, Math.Max(0, length - 1));
        if (previewPosition != frameTime)
        {
            previewPosition = frameTime;
            lastPreviewMotion = Environment.TickCount64;
            exactPreview = null;
            PreviewImage.Source = null;
            PreviewUnavailable.Visibility = frameExtractor.IsAvailable ? Visibility.Collapsed : Visibility.Visible;
            lastExactAttempt = -1;
        }
        RefreshPreview();
        return true;
    }

    private void RefreshPreview()
    {
        if (!frameExtractor.IsAvailable || currentPath is null)
            return;

        long length = player.Length;
        if (previewLength == 0 && length > 0 && player.IsSeekable)
        {
            previewLength = length;
            var index = new PreviewIndex();
            previewIndex = index;
            _ = PreparePreviewAsync(currentPath, length, index);
        }

        if (previewPosition < 0 || !PreviewCard.IsVisible)
            return;

        long interval = Math.Max(750, length / (PreviewIndex.MaxFrames - 1));
        BitmapSource? frame = exactPreview;
        if (frame is null && !previewCache.TryGetValue(previewPosition, out frame))
            frame = previewIndex?.FindFrame(previewPosition, Math.Max(5000, interval * 2));

        if (frame is not null)
        {
            PreviewImage.Source = frame;
            PreviewUnavailable.Visibility = Visibility.Collapsed;
        }

        if (exactPreviewRequest is not null || exactPreview is not null || previewCache.ContainsKey(previewPosition) ||
            lastExactAttempt == previewPosition)
            return;

        long idleTime = Environment.TickCount64 - lastPreviewMotion;
        if (idleTime >= (frame is null ? 45 : 300))
            _ = LoadPreviewAsync(currentPath, previewPosition, length, mediaGeneration);
    }

    private async Task PreparePreviewAsync(string path, long length, PreviewIndex index)
    {
        using var request = new CancellationTokenSource();
        previewIndexCancellation = request;
        try
        {
            await Task.Run(() => frameExtractor.PrepareAsync(path, length, index, request.Token));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or
                                      InvalidOperationException or NotSupportedException)
        {
        }
        finally
        {
            if (previewIndexCancellation == request)
                previewIndexCancellation = null;
        }
    }

    private async Task LoadPreviewAsync(string path, long time, long length, int generation)
    {
        using var request = new CancellationTokenSource();
        exactPreviewRequest = request;
        lastExactAttempt = time;
        try
        {
            BitmapSource? frame = await Task.Run(() => frameExtractor.ReadAsync(path, time, request.Token));
            if (frame is null && length - time < 1000 && time > 0 && generation == mediaGeneration)
                frame = await Task.Run(() => frameExtractor.ReadAsync(path, Math.Max(0, length - 1000), request.Token));
            if (request.IsCancellationRequested || generation != mediaGeneration)
                return;
            if (frame is not null)
            {
                const int cacheCapacity = 96;
                if (previewCache.Count >= cacheCapacity)
                    previewCache.Remove(previewCacheOrder.Dequeue());
                previewCache[time] = frame;
                previewCacheOrder.Enqueue(time);
                if (previewPosition == time)
                    exactPreview = frame;
            }
            else if (previewPosition == time && PreviewImage.Source is null)
            {
                PreviewUnavailable.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or
                                      InvalidOperationException or NotSupportedException or FileFormatException)
        {
            if (generation == mediaGeneration && previewPosition == time && PreviewImage.Source is null)
                PreviewUnavailable.Visibility = Visibility.Visible;
        }
        finally
        {
            if (exactPreviewRequest == request)
                exactPreviewRequest = null;
            if (generation == mediaGeneration)
                RefreshPreview();
        }
    }

    private void ResetPreviewIndex()
    {
        exactPreviewRequest?.Cancel();
        previewIndexCancellation?.Cancel();
        previewIndexCancellation = null;
        previewIndex = null;
        previewLength = 0;
        previewCache.Clear();
        previewCacheOrder.Clear();
    }

    private void HidePreview()
    {
        previewPosition = -1;
        lastExactAttempt = -1;
        exactPreview = null;
        PreviewCard.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        PreviewUnavailable.Visibility = frameExtractor.IsAvailable ? Visibility.Collapsed : Visibility.Visible;
        HoverTrack.ScaleX = 0;
        SeekDot.Visibility = PlayedTrack.ScaleX > 0 ? Visibility.Visible : Visibility.Collapsed;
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

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(Overlay);
        if (point == lastPointer && ControlBar.Visibility == Visibility.Visible)
            return;
        lastPointer = point;
        RevealControls();
    }

    private void OnPointerLeave(object sender, MouseEventArgs e) => lastPointer = null;

    private void RevealControls()
    {
        if (currentPath is null)
            return;
        if (ControlBar.Visibility != Visibility.Visible)
        {
            ControlBar.Visibility = Visibility.Visible;
            PositionCaptionBox(true);
        }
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
        if (ControlBar.IsMouseOver || scrubbing || settingsPage != SettingsPage.Closed)
            return;

        hideTimer.Stop();
        HidePreview();
        ControlBar.Visibility = Visibility.Collapsed;
        Overlay.Cursor = Cursors.None;
        PositionCaptionBox(false);
    }

    private void OnFullScreenClick(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        SetSettingsPage(SettingsPage.Closed);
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
            WindowChrome.GetWindowChrome(this).CaptionHeight = 0;
            WindowChrome.GetWindowChrome(this).ResizeBorderThickness = new Thickness(0);
            Video.Margin = new Thickness(0);
            ResizeMode = ResizeMode.NoResize;
            TitleBar.Visibility = Visibility.Collapsed;
            if (!NativeMethods.TryFillMonitor(handle, monitor, workArea: keepAtBottom))
                WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowChrome.GetWindowChrome(this).CaptionHeight = 36;
            WindowChrome.GetWindowChrome(this).ResizeBorderThickness = new Thickness(6);
            ResizeMode = ResizeMode.CanResize;
            TitleBar.Visibility = Visibility.Visible;
            Left = previousWindowBounds.Left;
            Top = previousWindowBounds.Top;
            Width = previousWindowBounds.Width;
            Height = previousWindowBounds.Height;
            WindowState = previousWindowState;
        }

        UpdateWindowButtons();
        UpdateWindowLayer(force: true);
        FullScreenIcon.Data = fullScreen ? ExitFullScreenGlyph : EnterFullScreenGlyph;
        string description = fullScreen ? "退出全屏 (F 或 Esc)" : "全屏 (F)";
        FullScreenButton.ToolTip = description;
        AutomationProperties.SetName(FullScreenButton, description);
        HidePreview();
        FocusPlayback();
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
        mediaGeneration++;
        CancelSpeedChange();
        refreshTimer.Stop();
        hideTimer.Stop();
        clickTimer.Stop();
        ResetPreviewIndex();
        CancelCaptionRequest();
        player.Stop();
        videoSurface.Detach();
        player.Dispose();
        libVlc.Dispose();
        base.OnClosed(e);
    }
}
