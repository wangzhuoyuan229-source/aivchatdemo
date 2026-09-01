using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace ChatApp.UI.Controls;

/// <summary>
/// TextBox whose automation peer never exposes the raw text value. The visual
/// password mask is preserved, but macOS/Windows accessibility clients only ever
/// receive a fixed placeholder value.
/// </summary>
public sealed class SecretTextBox : TextBox
{
    internal const string MaskedAutomationValue = "••••••";

    public SecretTextBox()
    {
        PasswordChar = '●';
        AutomationProperties.SetName(this, "密钥输入框（只显示掩码，不读取实际值）");
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new SecretTextBoxAutomationPeer(this);

    internal static string MaskValue(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty : MaskedAutomationValue;
}

internal sealed class SecretTextBoxAutomationPeer : ControlAutomationPeer, IValueProvider
{
    private readonly SecretTextBox _owner;

    public SecretTextBoxAutomationPeer(SecretTextBox owner) : base(owner) => _owner = owner;

    public bool IsReadOnly => _owner.IsReadOnly;

    public string? Value => SecretTextBox.MaskValue(_owner.Text);

    public void SetValue(string? value)
    {
        if (value is not null)
            _owner.Text = value;
    }

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Edit;
}
