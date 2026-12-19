using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Play;

public partial class MainWindow
{
    private const int SeekFeedbackWindow = 650;
    private long lastKeyboardSeekTime;
    private long? lastKeyboardSeekTarget;
    private long accumulatedSeek;

    private void ShowPlaybackFeedback(bool paused)
    {
        ResetSeekFeedback();
        PlaybackFeedbackIcon.Data = paused ? PauseGlyph : PlayGlyph;
        PlaybackFeedbackIcon.RenderTransform = paused ? Transform.Identity : new TranslateTransform(2, 0);

        var scale = new DoubleAnimation(0.82, 1, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        PlaybackFeedbackScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        PlaybackFeedbackScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        AnimateFeedback(PlaybackFeedback, restart: true);
    }

    private void ShowSeekFeedback(long delta, long target)
    {
        long now = Environment.TickCount64;
        bool forward = delta > 0;
        bool continues = lastKeyboardSeekTarget is not null && Math.Sign(accumulatedSeek) == Math.Sign(delta) &&
                         now - lastKeyboardSeekTime <= SeekFeedbackWindow;
        accumulatedSeek = continues ? accumulatedSeek + delta : delta;
        lastKeyboardSeekTime = now;
        lastKeyboardSeekTarget = target;

        PlaybackFeedback.BeginAnimation(OpacityProperty, null);
        var edge = forward ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        SeekFeedback.HorizontalAlignment = edge;
        SeekEdgeGlow.HorizontalAlignment = edge;
        SeekEdgeGlow.Margin = forward ? new Thickness(0, 0, -132, 0) : new Thickness(-132, 0, 0, 0);
        SeekEdgeGlow.RenderTransformOrigin = new Point(forward ? 0.75 : 0.25, 0.5);
        SeekArrows.Margin = forward ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 8, 0);
        Grid.SetColumn(SeekArrows, forward ? 1 : 0);
        Grid.SetColumn(SeekFeedbackText, forward ? 0 : 1);
        SeekArrowDirection.ScaleX = forward ? 1 : -1;
        long seconds = (Math.Abs(accumulatedSeek) + 999) / 1000;
        SeekFeedbackText.Text = forward ? $"+ {seconds}" : $"− {seconds}";
        AnimateFeedback(SeekFeedback, restart: !continues);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SeekFeedbackOffset.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(forward ? -9 : 9, 0, TimeSpan.FromMilliseconds(175)) { EasingFunction = ease });
        SeekGlowScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.62, 1, TimeSpan.FromMilliseconds(290)) { EasingFunction = ease });
        SeekEdgeGlow.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.85, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        SeekArrowEchoOffset.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(3, 10, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
        SeekArrowEcho.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.8, 0, TimeSpan.FromMilliseconds(310)) { EasingFunction = ease });
    }

    private static void AnimateFeedback(UIElement element, bool restart)
    {
        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(restart ? 0 : element.Opacity,
            KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(105))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310))));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(SeekFeedbackWindow)),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        element.BeginAnimation(OpacityProperty, fade);
    }

    private void ResetPlaybackFeedback()
    {
        PlaybackFeedback.BeginAnimation(OpacityProperty, null);
        ResetSeekFeedback();
    }

    private void ResetSeekFeedback()
    {
        lastKeyboardSeekTarget = null;
        accumulatedSeek = 0;
        SeekFeedback.BeginAnimation(OpacityProperty, null);
        SeekEdgeGlow.BeginAnimation(OpacityProperty, null);
        SeekArrowEcho.BeginAnimation(OpacityProperty, null);
    }
}
