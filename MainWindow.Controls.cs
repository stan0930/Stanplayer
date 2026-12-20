using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;

namespace Play;

public partial class MainWindow
{
    private enum SettingsPage { Closed, Main, Speed, Captions }

    private static readonly Geometry AutoPlayOn = Geometry.Parse("M1,0 L8,4 L1,8 Z");
    private static readonly Geometry AutoPlayOff = Geometry.Parse("M1,0 H3 V8 H1 Z M5,0 H7 V8 H5 Z");
    private static readonly Duration ControlAnimation = TimeSpan.FromMilliseconds(120);

    private SettingsPage settingsPage;
    private TrackDescription[] captionTracks = [];
    private int captionTrack = -1;
    private int lastCaptionTrack = -1;
    private bool captionTracksDiscovered;
    private bool captionsWanted;
    private bool autoPlay;
    private int mediaGeneration;
    private bool volumeExpanded;
    private readonly Dictionary<int, SubtitleText?> captionCache = new();
    private CancellationTokenSource? captionRequest;
    private SubtitleText? activeCaptionText;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateWindowButtons()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        string label = maximized ? "向下还原" : "最大化";
        MaximizeButton.ToolTip = label;
        AutomationProperties.SetName(MaximizeButton, label);
        Video.Margin = fullScreen || maximized ? new Thickness(0) : new Thickness(6, 0, 6, 6);
        WindowChrome.GetWindowChrome(this).CornerRadius = new CornerRadius(fullScreen || maximized ? 0 : WindowCornerRadius);
    }

    private void OnVolumeHoverChanged(object sender, MouseEventArgs e) => UpdateVolumeReveal();

    private void OnVolumeStateChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateVolumeReveal();

    private void UpdateVolumeReveal()
    {
        if (VolumeReveal is null || VolumeSlider is null)
            return;

        bool expand = VolumeGroup.IsMouseOver || VolumeGroup.IsKeyboardFocusWithin || VolumeGroup.IsMouseCaptureWithin;
        if (volumeExpanded == expand)
            return;

        volumeExpanded = expand;
        VolumeSlider.IsEnabled = expand;
        VolumeReveal.BeginAnimation(WidthProperty, new DoubleAnimation(VolumeReveal.Width, expand ? VolumeSlider.Width + 5 : 0, ControlAnimation)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void OnAutoPlayClick(object sender, RoutedEventArgs e)
    {
        autoPlay = !autoPlay;
        UpdateAutoPlayButton();
        FocusPlayback();
        RevealControls();
        if (autoPlay && ended && currentPath is string path)
            _ = PlayNextAsync(path, mediaGeneration);
    }

    private void UpdateAutoPlayButton()
    {
        AutoPlayGlyph.Data = autoPlay ? AutoPlayOn : AutoPlayOff;
        AutoPlayKnob.HorizontalAlignment = autoPlay ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        AutoPlayTrack.Opacity = autoPlay ? 1 : 0.7;
        string label = autoPlay ? "自动播放已开启" : "自动播放已关闭";
        AutomationProperties.SetName(AutoPlayButton, label);
        AutoPlayButton.ToolTip = label;
    }

    private async Task PlayNextAsync(string path, int generation)
    {
        var (_, next) = await Task.Run(() => VideoFiles.FindAdjacent(path));
        if (next is not null && autoPlay && generation == mediaGeneration && ended &&
            player.State == VLCState.Ended)
            OpenVideo(next);
    }

    private void OnPreviousVideoClick(object sender, RoutedEventArgs e) => OpenAdjacentVideo(previous: true);

    private void OnNextVideoClick(object sender, RoutedEventArgs e) => OpenAdjacentVideo(previous: false);

    private async void OpenAdjacentVideo(bool previous)
    {
        if (currentPath is not string path)
            return;

        int generation = mediaGeneration;
        var adjacent = await Task.Run(() => VideoFiles.FindAdjacent(path));
        if (generation != mediaGeneration)
            return;

        string? destination = previous ? adjacent.Previous : adjacent.Next;
        if (destination is not null)
            OpenVideo(destination);
        else
            UpdateAdjacentButtons(adjacent);
    }

    private async Task RefreshAdjacentButtonsAsync(string path, int generation)
    {
        var adjacent = await Task.Run(() => VideoFiles.FindAdjacent(path));
        if (generation == mediaGeneration)
            UpdateAdjacentButtons(adjacent);
    }

    private void UpdateAdjacentButtons((string? Previous, string? Next) adjacent)
    {
        PreviousVideoButton.IsEnabled = adjacent.Previous is not null;
        PreviousVideoButton.ToolTip = adjacent.Previous is string previous
            ? $"上一个视频 · {System.IO.Path.GetFileName(previous)}" : "没有上一个视频";
        NextVideoButton.IsEnabled = adjacent.Next is not null;
        NextVideoButton.ToolTip = adjacent.Next is string next
            ? $"下一个视频 · {System.IO.Path.GetFileName(next)}" : "没有下一个视频";
    }

    private void ResetCaptionTracks()
    {
        CancelCaptionRequest();
        captionCache.Clear();
        activeCaptionText = null;
        SetCaptionText("");
        captionTracks = [];
        captionTracksDiscovered = false;
        lastCaptionTrack = -1;
        captionTrack = -1;
        UpdateCaptionButton();
    }

    private void RefreshCaptionTracks()
    {
        if (captionTracksDiscovered || player.VideoTrackCount == 0)
            return;

        var tracks = player.SpuDescription.Where(track => track.Id >= 0).ToArray();
        if (tracks.Length == 0)
            return;

        captionTracks = tracks;
        captionTracksDiscovered = true;
        lastCaptionTrack = player.Spu >= 0 ? player.Spu : tracks[0].Id;
        ApplyCaptionTrack(captionsWanted ? lastCaptionTrack : -1);
    }

    private void OnCaptionsClick(object sender, RoutedEventArgs e) => ToggleCaptions();

    private void ToggleCaptions()
    {
        if (captionTracks.Length == 0)
            return;

        ApplyCaptionTrack(captionTrack >= 0 ? -1 : lastCaptionTrack);
        FocusPlayback();
        RevealControls();
    }

    private void ApplyCaptionTrack(int id)
    {
        CancelCaptionRequest();
        activeCaptionText = null;
        SetCaptionText("");
        if (player.Spu >= 0)
            player.SetSpu(-1);

        captionTrack = id;
        captionsWanted = id >= 0;
        if (captionsWanted && currentPath is string path)
        {
            lastCaptionTrack = id;
            if (captionCache.TryGetValue(id, out var cached))
                UseCaptionTrack(id, cached);
            else
                _ = LoadCaptionTrackAsync(path, id, Array.FindIndex(captionTracks, track => track.Id == id));
        }

        UpdateCaptionButton();
        if (settingsPage != SettingsPage.Closed)
            PopulateSettings();
    }

    private async Task LoadCaptionTrackAsync(string path, int id, int trackIndex)
    {
        using var request = new CancellationTokenSource();
        captionRequest = request;
        try
        {
            SubtitleText? captions = await SubtitleText.LoadAsync(path, trackIndex, request.Token);
            if (!request.IsCancellationRequested)
            {
                captionCache[id] = captions;
                UseCaptionTrack(id, captions);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (captionRequest == request)
                captionRequest = null;
        }
    }

    private void UseCaptionTrack(int id, SubtitleText? captions)
    {
        activeCaptionText = captions;
        if (captions is null)
            player.SetSpu(id);
        UpdateCaptionText();
    }

    private void CancelCaptionRequest()
    {
        captionRequest?.Cancel();
        captionRequest = null;
    }

    private void UpdateCaptionText()
    {
        SetCaptionText(ended || activeCaptionText is null ? "" : activeCaptionText.At(player.Time));
    }

    private void SetCaptionText(string text)
    {
        if (CaptionText.Text != text)
            CaptionText.Text = text;
        CaptionBox.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PositionCaptionBox(bool controlsVisible)
    {
        CaptionBox.Margin = new Thickness(24, 0, 24, controlsVisible ? 66 : 22);
    }

    private void UpdateCaptionButton()
    {
        bool available = captionTracks.Length > 0;
        CaptionsButton.IsEnabled = available;
        CaptionsIndicator.Visibility = captionTrack >= 0 ? Visibility.Visible : Visibility.Collapsed;
        string label = !available ? "没有内嵌字幕" : captionTrack >= 0 ? "关闭字幕" : "开启字幕";
        CaptionsButton.ToolTip = label + " (C)";
        AutomationProperties.SetName(CaptionsButton, label);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        SetSettingsPage(settingsPage == SettingsPage.Closed ? SettingsPage.Main : SettingsPage.Closed);

    private void OnOverlayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (settingsPage == SettingsPage.Closed || SettingsPanel.IsMouseOver || SettingsButton.IsMouseOver)
            return;

        SetSettingsPage(SettingsPage.Closed);
        if (VideoInput.IsMouseOver)
            e.Handled = true;
    }

    private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        CaptionText.FontSize = Math.Clamp(e.NewSize.Height * 0.036, 14, 28);
        SettingsPanel.MaxHeight = Math.Min(306, Math.Max(48, e.NewSize.Height - 80));

        bool compact = e.NewSize.Width < 420;
        double buttonWidth = compact ? 25 : 36;
        PlayButton.Width = buttonWidth;
        PreviousVideoButton.Width = buttonWidth;
        NextVideoButton.Width = buttonWidth;
        PinButton.Width = buttonWidth;
        MuteButton.Width = buttonWidth;
        CaptionsButton.Width = buttonWidth;
        SettingsButton.Width = buttonWidth;
        FullScreenButton.Width = buttonWidth;
        AutoPlayButton.Width = compact ? 30 : 41;
        ControlContent.Margin = compact ? new Thickness(8, 0, 8, 7) : new Thickness(12, 0, 12, 7);
        TimePill.Padding = compact ? new Thickness(4, 0, 4, 0) : new Thickness(9, 0, 9, 0);

        double sliderWidth = compact ? 42 : 73;
        OpenButton.Padding = compact ? new Thickness(5, 0, 5, 0) : new Thickness(9, 0, 9, 0);
        if (VolumeSlider.Width != sliderWidth)
        {
            VolumeSlider.Width = sliderWidth;
            if (volumeExpanded)
            {
                VolumeReveal.BeginAnimation(WidthProperty, null);
                VolumeReveal.Width = sliderWidth + 5;
            }
        }
    }

    private void SetSettingsPage(SettingsPage page)
    {
        if (settingsPage == page)
            return;

        SettingsPage previousPage = settingsPage;
        bool wasOpen = previousPage != SettingsPage.Closed;
        bool open = page != SettingsPage.Closed;
        double previousHeight = SettingsPanel.ActualHeight;
        double direction = page == SettingsPage.Main ? -1 : 1;
        BitmapSource? previous = wasOpen && open ? CaptureSettingsPage() : null;
        StopSettingsTransition();

        settingsPage = page;
        if (open != wasOpen)
        {
            SettingsRotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(open ? 45 : 0, ControlAnimation));
            SettingsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open)
                HidePreview();
        }
        SpeedControls.Visibility = page == SettingsPage.Speed ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            PopulateSettings();
            SettingsScroll.ScrollToTop();
            SettingsPanel.Focus();
            AnimateSettingsPage(previous, previousHeight, direction);
        }
        else if (wasOpen && ControlBar.IsVisible)
        {
            SettingsButton.Focus();
        }
        if (currentPath is not null)
            RevealControls();
    }

    private BitmapSource? CaptureSettingsPage()
    {
        if (SettingsScroll.ActualWidth < 1 || SettingsScroll.ActualHeight < 1)
            return null;

        var dpi = VisualTreeHelper.GetDpi(SettingsScroll);
        var snapshot = new RenderTargetBitmap((int)Math.Ceiling(SettingsScroll.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(SettingsScroll.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY,
            PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            var area = new Rect(SettingsScroll.RenderSize);
            var brush = new VisualBrush(SettingsScroll) { Viewbox = area, ViewboxUnits = BrushMappingMode.Absolute };
            drawing.DrawRectangle(brush, null, area);
        }
        snapshot.Render(visual);
        snapshot.Freeze();
        return snapshot;
    }

    private void AnimateSettingsPage(BitmapSource? previous, double previousHeight, double direction)
    {
        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (previous is null)
        {
            SettingsPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            SettingsSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, duration) { EasingFunction = ease });
            return;
        }

        Thickness padding = SettingsPanel.Padding;
        SettingsContent.Measure(new Size(SettingsPanel.Width - padding.Left - padding.Right, double.PositiveInfinity));
        double nextHeight = Math.Min(SettingsPanel.MaxHeight, SettingsContent.DesiredSize.Height + padding.Top + padding.Bottom);
        SettingsOutgoing.Source = previous;
        SettingsOutgoing.Visibility = Visibility.Visible;
        SettingsScroll.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        SettingsSlide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(direction * 22, 0, duration) { EasingFunction = ease });
        SettingsOutgoingSlide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, direction * -21, duration) { EasingFunction = ease });
        SettingsOutgoing.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = ease
        });
        var height = new DoubleAnimation(previousHeight, nextHeight, duration) { EasingFunction = ease };
        height.Completed += (_, _) =>
        {
            SettingsPanel.BeginAnimation(HeightProperty, null);
            SettingsOutgoing.Visibility = Visibility.Collapsed;
            SettingsOutgoing.Source = null;
        };
        SettingsPanel.BeginAnimation(HeightProperty, height);
    }

    private void StopSettingsTransition()
    {
        SettingsPanel.BeginAnimation(HeightProperty, null);
        SettingsPanel.BeginAnimation(OpacityProperty, null);
        SettingsScroll.BeginAnimation(OpacityProperty, null);
        SettingsSlide.BeginAnimation(TranslateTransform.XProperty, null);
        SettingsSlide.BeginAnimation(TranslateTransform.YProperty, null);
        SettingsOutgoing.BeginAnimation(OpacityProperty, null);
        SettingsOutgoingSlide.BeginAnimation(TranslateTransform.XProperty, null);
        SettingsOutgoing.Visibility = Visibility.Collapsed;
        SettingsOutgoing.Source = null;
    }

    private void PopulateSettings()
    {
        SettingsItems.Children.Clear();
        switch (settingsPage)
        {
            case SettingsPage.Main:
                float selectedSpeed = pendingSpeed ?? player.Rate;
                string rate = Math.Abs(selectedSpeed - 1) < 0.01 ? "正常" : $"{selectedSpeed:0.##}×";
                AddSettingsRow("播放速度", rate + "  ›", () => SetSettingsPage(SettingsPage.Speed), icon: "\uE945");
                string caption = captionTrack < 0 ? "关闭" : captionTracks.FirstOrDefault(track => track.Id == captionTrack).Name ?? "开启";
                AddSettingsRow("字幕", captionTracks.Length > 0 ? caption + "  ›" : "不可用",
                    () => SetSettingsPage(SettingsPage.Captions), captionTracks.Length > 0, "\uE8BA");
                break;
            case SettingsPage.Speed:
                AddSettingsRow("‹  播放速度", "", () => SetSettingsPage(SettingsPage.Main));
                SyncSpeedControls(pendingSpeed ?? player.Rate);
                break;
            case SettingsPage.Captions:
                AddSettingsRow("‹  字幕", "", () => SetSettingsPage(SettingsPage.Main));
                AddSettingsRow("关闭", captionTrack < 0 ? "✓" : "", () =>
                {
                    ApplyCaptionTrack(-1);
                    SetSettingsPage(SettingsPage.Main);
                });
                foreach (var track in captionTracks)
                {
                    AddSettingsRow(track.Name, captionTrack == track.Id ? "✓" : "", () =>
                    {
                        ApplyCaptionTrack(track.Id);
                        SetSettingsPage(SettingsPage.Main);
                    });
                }
                break;
        }
    }

    private void AddSettingsRow(string label, string value, Action action, bool enabled = true, string? icon = null)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 103 });
        var name = new DockPanel();
        if (icon is not null)
        {
            var glyph = new TextBlock
            {
                Text = icon,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 15,
                Width = 24,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(glyph, Dock.Left);
            name.Children.Add(glyph);
        }
        name.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(name);
        var detail = new TextBlock
        {
            Text = value,
            Foreground = Brushes.LightGray,
            Margin = new Thickness(8, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(detail, 1);
        row.Children.Add(detail);

        var button = new Button
        {
            Style = (Style)FindResource("SettingsRow"),
            Content = row,
            IsEnabled = enabled
        };
        AutomationProperties.SetName(button, string.IsNullOrEmpty(value) ? label : $"{label} {value}");
        button.Click += (_, _) => action();
        SettingsItems.Children.Add(button);
    }
}
