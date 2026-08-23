using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace ChatApp.UI.Controls;

/// <summary>
/// TextBox that leaves active IME composition entirely to Avalonia and only
/// converts an unmodified Enter into an application command after composition ends.
/// </summary>
public sealed class ImeTextBox : TextBox
{
    public static readonly StyledProperty<bool> SubmitOnEnterProperty =
        AvaloniaProperty.Register<ImeTextBox, bool>(nameof(SubmitOnEnter));

    private TextPresenter? presenter;

    public ImeTextBox()
    {
        InputMethod.SetIsInputMethodEnabled(this, true);
    }

    public bool SubmitOnEnter
    {
        get => GetValue(SubmitOnEnterProperty);
        set => SetValue(SubmitOnEnterProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBox);

    public event EventHandler<KeyEventArgs>? CommandKeyPressed;
    public event EventHandler? SubmitRequested;

    internal bool IsComposing => !string.IsNullOrEmpty(presenter?.PreeditText);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        presenter = e.NameScope.Find<TextPresenter>("PART_TextPresenter");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsComposing)
        {
            base.OnKeyDown(e);
            return;
        }

        if (IsCommandKey(e.Key))
        {
            CommandKeyPressed?.Invoke(this, e);
            if (e.Handled)
                return;
        }

        if (ShouldSubmit(e.Key, e.KeyModifiers, SubmitOnEnter, isComposing: false))
        {
            e.Handled = true;
            SubmitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        base.OnKeyDown(e);
    }

    internal static bool ShouldSubmit(
        Key key,
        KeyModifiers modifiers,
        bool submitOnEnter,
        bool isComposing) =>
        submitOnEnter &&
        !isComposing &&
        modifiers == KeyModifiers.None &&
        (key == Key.Enter || key == Key.Return);

    private static bool IsCommandKey(Key key) =>
        key is Key.Enter or Key.Return or Key.Up or Key.Down or Key.Escape;
}
