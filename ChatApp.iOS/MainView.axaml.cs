using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace ChatApp.iOS;

public sealed partial class MainView : UserControl
{
    public MainView() => AvaloniaXamlLoader.Load(this);
}
