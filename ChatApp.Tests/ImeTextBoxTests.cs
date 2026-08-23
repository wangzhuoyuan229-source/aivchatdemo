using Avalonia.Controls;
using Avalonia.Input;
using ChatApp.UI.Controls;

namespace ChatApp.Tests;

public sealed class ImeTextBoxTests
{
    [Fact]
    public void UsesNativeTextBoxThemeSoEditorIsRenderedAndClickable()
    {
        var input = new ImeTextBox();

        Assert.Equal(typeof(TextBox), input.StyleKey);
    }

    [Fact]
    public void PlainEnterRequestsSubmitWhenCompositionIsInactive()
    {
        Assert.True(ImeTextBox.ShouldSubmit(
            Key.Enter,
            KeyModifiers.None,
            submitOnEnter: true,
            isComposing: false));
    }

    [Fact]
    public void EnterNeverSubmitsWhileImeCompositionIsActive()
    {
        Assert.False(ImeTextBox.ShouldSubmit(
            Key.Enter,
            KeyModifiers.None,
            submitOnEnter: true,
            isComposing: true));
        Assert.False(ImeTextBox.ShouldSubmit(
            Key.Return,
            KeyModifiers.None,
            submitOnEnter: true,
            isComposing: true));
    }

    [Fact]
    public void ShiftEnterRemainsMultilineInput()
    {
        Assert.False(ImeTextBox.ShouldSubmit(
            Key.Enter,
            KeyModifiers.Shift,
            submitOnEnter: true,
            isComposing: false));
    }

    [Fact]
    public void OrdinaryTextBoxesDoNotConvertEnterIntoSubmit()
    {
        Assert.False(ImeTextBox.ShouldSubmit(
            Key.Enter,
            KeyModifiers.None,
            submitOnEnter: false,
            isComposing: false));
    }
}
