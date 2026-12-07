using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace ChatApp.UI;

internal sealed class Notice
{
    private static readonly TimeSpan Motion = TimeSpan.FromMilliseconds(200);
    private readonly Control host;
    private readonly TextBlock label;
    private readonly TranslateTransform slide = new() { Y = 24 };
    private IDisposable? timer;
    private IDisposable? preferenceTimer;
    private bool dismissing;

    public Notice(Control host, TextBlock label)
    {
        this.host = host;
        this.label = label;
        host.IsVisible = false;
        host.Opacity = 0;
        host.RenderTransform = slide;
    }

    public void Show(string? text, bool persistent = false)
    {
        timer?.Dispose();
        UpdateMotionPreference();
        if (string.IsNullOrEmpty(text))
        {
            Dismiss();
            return;
        }
        dismissing = false;
        label.Text = text;
        host.IsVisible = true;
        slide.Y = 0;
        host.Opacity = 1;
        if (host.Transitions is not null)
            StartPreferenceCheck();
        if (!persistent)
            timer = DispatcherTimer.RunOnce(Dismiss, TimeSpan.FromSeconds(3));
    }

    private void Dismiss()
    {
        if (!host.IsVisible)
            return;
        dismissing = true;
        UpdateMotionPreference();
        if (host.Transitions is null)
        {
            FinishDismissal();
            return;
        }
        host.Opacity = 0;
        slide.Y = 24;
        StartPreferenceCheck();
        timer = DispatcherTimer.RunOnce(FinishDismissal, Motion);
    }

    private void FinishDismissal()
    {
        host.IsVisible = false;
        dismissing = false;
        preferenceTimer?.Dispose();
        preferenceTimer = null;
        host.Opacity = 0;
        slide.Y = 24;
    }

    private void UpdateMotionPreference()
    {
        if (!MotionPreferences.Allowed)
        {
            host.Transitions = null;
            slide.Transitions = null;
        }
        else if (host.Transitions is null)
        {
            host.Transitions = [new DoubleTransition { Property = Visual.OpacityProperty, Duration = Motion }];
            slide.Transitions = [new DoubleTransition { Property = TranslateTransform.YProperty, Duration = Motion, Easing = new CubicEaseOut() }];
        }
    }

    private void StartPreferenceCheck()
    {
        preferenceTimer?.Dispose();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        preferenceTimer = DispatcherTimer.Run(() =>
        {
            if (!MotionPreferences.Allowed)
            {
                UpdateMotionPreference();
                if (dismissing)
                    FinishDismissal();
                else
                {
                    host.Opacity = 1;
                    slide.Y = 0;
                }
                return false;
            }
            return clock.Elapsed < Motion;
        }, TimeSpan.FromMilliseconds(60));
    }
}
