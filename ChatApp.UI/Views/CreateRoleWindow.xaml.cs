using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using ChatApp.UI.ViewModels;

namespace ChatApp.UI.Views;

public partial class CreateRoleWindow : Window
{
    public CreateRoleWindow() => AvaloniaXamlLoader.Load(this);

    private async void SelectAvatar_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreateRoleViewModel viewModel) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择角色头像",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("图片")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"],
                    MimeTypes = ["image/png", "image/jpeg", "image/webp"]
                }
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            await viewModel.UseUploadedAvatarAsync(path);
    }
}
