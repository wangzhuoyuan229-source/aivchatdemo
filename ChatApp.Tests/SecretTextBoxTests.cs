using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using ChatApp.UI.Controls;

namespace ChatApp.Tests;

public class SecretTextBoxTests
{
    [Fact]
    public void AutomationPeerNeverExposesRawValue()
    {
        var box = new SecretTextBox { Text = "sk-super-secret-value" };

        var peer = ControlAutomationPeer.CreatePeerForElement(box);
        var provider = Assert.IsAssignableFrom<IValueProvider>(peer);

        Assert.Equal(SecretTextBox.MaskedAutomationValue, provider.Value);
        Assert.NotEqual("sk-super-secret-value", provider.Value);

        var automationName = AutomationProperties.GetName(box);
        Assert.False(string.IsNullOrWhiteSpace(automationName));
        Assert.DoesNotContain("sk-super-secret-value", automationName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmptySecretMasksToEmptyValue()
    {
        Assert.Equal(string.Empty, SecretTextBox.MaskValue(null));
        Assert.Equal(string.Empty, SecretTextBox.MaskValue(string.Empty));
        Assert.Equal(SecretTextBox.MaskedAutomationValue, SecretTextBox.MaskValue("sk-anything"));
    }
}
