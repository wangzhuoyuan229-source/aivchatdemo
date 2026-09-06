using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using ChatApp.UI.Behaviors;

namespace ChatApp.Tests;

public sealed class UiMotionTests
{
    [Theory]
    [InlineData(0.45)]
    [InlineData(0.8)]
    public void AnimationBaselinePreservesFractionalStyleOpacity(double opacity)
    {
        var surface = new Border();
        surface.SetValue(Visual.OpacityProperty, opacity, BindingPriority.Style);

        Assert.Equal(opacity, UiMotion.GetBaseOpacity(surface));
    }

    [Fact]
    public void AnimationBaselineUsesFullOpacityWhenNoValueIsSet()
    {
        Assert.Equal(1d, UiMotion.GetBaseOpacity(new Border()));
    }

    [Fact]
    public void DetachedOrHiddenSurfaceRetainsItsOpacityAndInputState()
    {
        var transform = new TranslateTransform(3, 4);
        var surface = new Border
        {
            Opacity = 0.8,
            RenderTransform = transform,
            IsHitTestVisible = false,
            IsVisible = false
        };

        UiMotion.SetIsEnabled(surface, true);
        UiMotion.SetTrigger(surface, "first-conversation");
        surface.IsVisible = true;
        UiMotion.SetTrigger(surface, "second-conversation");
        surface.IsVisible = false;
        UiMotion.SetIsEnabled(surface, false);

        Assert.Equal(0.8, surface.Opacity);
        Assert.Same(transform, surface.RenderTransform);
        Assert.False(surface.IsHitTestVisible);
        Assert.False(surface.IsVisible);
    }

    [Fact]
    public void EnablingAndDisablingMotionDoesNotReplaceStyleOpacity()
    {
        var surface = new ContentControl();
        surface.SetValue(Visual.OpacityProperty, 0.45, BindingPriority.Style);

        UiMotion.SetIsEnabled(surface, true);
        surface.Content = new Border();
        UiMotion.SetTrigger(surface, "settings");
        UiMotion.SetIsEnabled(surface, false);

        surface.SetValue(Visual.OpacityProperty, 0.7, BindingPriority.Style);
        Assert.Equal(0.7, surface.Opacity);
        Assert.Null(surface.RenderTransform);
        Assert.True(surface.IsHitTestVisible);
    }
}
