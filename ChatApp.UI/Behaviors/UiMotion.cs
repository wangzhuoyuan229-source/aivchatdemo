using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ChatApp.UI.Behaviors;

/// <summary>
/// A short, non-blocking fade when a surface opens or its navigation content changes.
/// Opacity-only motion also provides the reduced-motion variant on platforms that do
/// not expose the system motion preference through Avalonia's platform settings.
/// </summary>
public sealed class UiMotion : AvaloniaObject
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<UiMotion, Control, bool>("IsEnabled");

    public static readonly AttachedProperty<object?> TriggerProperty =
        AvaloniaProperty.RegisterAttached<UiMotion, Control, object?>("Trigger");

    private static readonly ConditionalWeakTable<Control, MotionState> states = new();

    static UiMotion()
    {
        IsEnabledProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            if (GetIsEnabled(control))
                states.GetValue(control, owner => new MotionState(owner)).Queue();
            else if (states.TryGetValue(control, out var state))
            {
                state.Dispose();
                states.Remove(control);
            }
        });
    }

    public static bool GetIsEnabled(Control control) => control.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(Control control, bool value) => control.SetValue(IsEnabledProperty, value);
    public static object? GetTrigger(Control control) => control.GetValue(TriggerProperty);
    public static void SetTrigger(Control control, object? value) => control.SetValue(TriggerProperty, value);

    internal static double GetBaseOpacity(Control control) =>
        control.GetBaseValue(Visual.OpacityProperty).GetValueOrDefault(1d);

    private sealed class MotionState : IDisposable
    {
        private readonly Control owner;
        private CancellationTokenSource? cancellation;
        private Control? animatedTarget;
        private bool queued;
        private bool disposed;

        public MotionState(Control owner)
        {
            this.owner = owner;
            owner.AttachedToVisualTree += OnAttached;
            owner.DetachedFromVisualTree += OnDetached;
            owner.PropertyChanged += OnPropertyChanged;
            if (owner is Window window)
            {
                window.Opened += OnOpened;
                window.Closed += OnClosed;
            }
            else if (owner is Popup popup)
            {
                popup.Opened += OnOpened;
                popup.Closed += OnClosed;
            }
        }

        public void Queue()
        {
            if (disposed || queued || GetTarget() is not { } target ||
                !target.IsAttachedToVisualTree() ||
                (!ReferenceEquals(owner, target) && GetIsEnabled(target)))
                return;

            queued = true;
            Dispatcher.UIThread.Post(RunQueued, DispatcherPriority.Render);
        }

        private Control? GetTarget() => owner switch
        {
            Window window => window.IsVisible ? window.Content as Control : null,
            Popup popup => popup.IsOpen ? popup.Child : null,
            _ => owner
        };

        private void RunQueued()
        {
            queued = false;
            if (disposed || GetTarget() is not { IsEffectivelyVisible: true } target ||
                !target.IsAttachedToVisualTree() ||
                (!ReferenceEquals(owner, target) && GetIsEnabled(target)))
                return;

            // Retarget an interrupted fade from its current value, without flashing
            // back to the entrance value. Animation values never replace a binding.
            var currentOpacity = ReferenceEquals(animatedTarget, target) ? target.Opacity : (double?)null;
            Cancel();
            var opacity = GetBaseOpacity(target);
            var animation = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(180),
                Easing = new SplineEasing(0.23, 1, 0.32, 1),
                FillMode = FillMode.None,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0),
                        Setters = { new Setter(Visual.OpacityProperty, currentOpacity ?? opacity * 0.65) }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1),
                        Setters = { new Setter(Visual.OpacityProperty, opacity) }
                    }
                }
            };
            var source = new CancellationTokenSource();
            cancellation = source;
            animatedTarget = target;
            _ = AnimateAsync(animation, target, source);
        }

        private async Task AnimateAsync(Animation animation, Control target, CancellationTokenSource source)
        {
            try
            {
                await animation.RunAsync(target, source.Token);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                // Hiding, replacing or detaching a surface cancels only its fade.
            }
            finally
            {
                if (ReferenceEquals(cancellation, source))
                {
                    cancellation = null;
                    animatedTarget = null;
                }
                source.Dispose();
            }
        }

        private void Cancel()
        {
            var source = cancellation;
            cancellation = null;
            animatedTarget = null;
            source?.Cancel();
        }

        private void OnAttached(object? sender, VisualTreeAttachmentEventArgs args) => Queue();
        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs args) => Cancel();
        private void OnOpened(object? sender, EventArgs args) => Queue();
        private void OnClosed(object? sender, EventArgs args) => Cancel();

        private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == Visual.IsVisibleProperty)
            {
                if (owner.IsVisible)
                    Queue();
                else
                    Cancel();
            }
            if (args.Property == TriggerProperty || args.Property == ContentControl.ContentProperty)
                Queue();
        }

        public void Dispose()
        {
            disposed = true;
            Cancel();
            owner.AttachedToVisualTree -= OnAttached;
            owner.DetachedFromVisualTree -= OnDetached;
            owner.PropertyChanged -= OnPropertyChanged;
            if (owner is Window window)
            {
                window.Opened -= OnOpened;
                window.Closed -= OnClosed;
            }
            else if (owner is Popup popup)
            {
                popup.Opened -= OnOpened;
                popup.Closed -= OnClosed;
            }
        }
    }
}
