using System.Xml.Linq;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public class ReleaseBaselineTests
{
    private const string ExpectedVersion = "1.4.7";

    [Fact]
    public void ProductVersionIsConsistentAcrossReleaseFiles()
    {
        var root = FindRepositoryRoot();
        var project = XDocument.Load(Path.Combine(root, "ChatApp.UI", "ChatApp.UI.csproj"));
        var version = project.Descendants("Version").Single().Value;
        var assemblyVersion = project.Descendants("AssemblyVersion").Single().Value;
        var fileVersion = project.Descendants("FileVersion").Single().Value;

        Assert.Equal(ExpectedVersion, version);
        Assert.Equal($"{ExpectedVersion}.0", assemblyVersion);
        Assert.Equal($"{ExpectedVersion}.0", fileVersion);
        Assert.Contains($"<string>{ExpectedVersion}</string>",
            File.ReadAllText(Path.Combine(root, "ChatApp.UI", "Platforms", "macOS", "Info.plist")));
        var mainWindow = XDocument.Load(Path.Combine(root, "ChatApp.UI", "MainWindow.xaml"));
        Assert.Equal("{Binding WindowTitle}", mainWindow.Root?.Attribute("Title")?.Value);
        var mainViewModel = new MainViewModel(null!, NullLogger<MainViewModel>.Instance);
        Assert.Equal($"AI 角色扮演聊天 v{ExpectedVersion}", mainViewModel.WindowTitle);
        var staticVersionLabels = mainWindow.Descendants()
            .Where(element => element.Name.LocalName == "TextBlock")
            .Select(element => element.Attribute("Text")?.Value)
            .Where(text => text?.StartsWith("v", StringComparison.Ordinal) == true
                && Version.TryParse(text[1..], out _));
        Assert.All(staticVersionLabels, text => Assert.Equal($"v{ExpectedVersion}", text));
        Assert.Contains($"当前版本：**v{ExpectedVersion}**",
            File.ReadAllText(Path.Combine(root, "README.md")));
        Assert.Contains($"## [{ExpectedVersion}] - 2026-09-06",
            File.ReadAllText(Path.Combine(root, "CHANGELOG.md")));
    }

    [Fact]
    public void UnfinishedGroupChatModeIsNotExposedAndMigratesToHybrid()
    {
        var settings = new AiSettings
        {
            GroupChat = new GroupChatSettings { Mode = GroupChatMode.FreeForAll }
        };

        Assert.True(settings.MigrateToRemoteApiOnly());
        Assert.Equal(GroupChatMode.Hybrid, settings.GroupChat.Mode);

        var viewModel = new SettingsViewModel(
            new MemoryConfigurationService(),
            new MemoryUiSettingsService());
        Assert.Equal(
            new[] { GroupChatMode.RoundRobin, GroupChatMode.Hybrid },
            viewModel.GroupChatModeOptions);
    }

    [Fact]
    public void UnfinishedExtensionTogglesAreNotRendered()
    {
        var root = FindRepositoryRoot();
        var settingsView = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "SettingsView.xaml"));

        Assert.DoesNotContain("启用语音交互", settingsView);
        Assert.DoesNotContain("启用角色好感度系统", settingsView);
    }

    [Fact]
    public void RecentGroupChatsExposeDeleteCommand()
    {
        var root = FindRepositoryRoot();
        var roleListView = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "RoleListView.xaml"));

        Assert.Contains("DeleteGroupChatCommand", roleListView);
        Assert.Contains("Content=\"删除\"", roleListView);
    }

    [Fact]
    public void RoleLibrarySwitchesBetweenIndependentRoleAndGroupSections()
    {
        var viewModel = new RoleListViewModel(
            null!, null!, null!, NullLogger<RoleListViewModel>.Instance, null!);

        Assert.True(viewModel.IsRolesSection);
        Assert.False(viewModel.IsGroupChatsSection);

        viewModel.ShowGroupChatsSectionCommand.Execute(null);
        Assert.False(viewModel.IsRolesSection);
        Assert.True(viewModel.IsGroupChatsSection);

        viewModel.ShowRolesSectionCommand.Execute(null);
        Assert.True(viewModel.IsRolesSection);
        Assert.False(viewModel.IsGroupChatsSection);

        var root = FindRepositoryRoot();
        var roleListView = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "RoleListView.xaml"));
        Assert.Contains("ShowRolesSectionCommand", roleListView);
        Assert.Contains("ShowGroupChatsSectionCommand", roleListView);
        Assert.Contains("IsVisible=\"{Binding IsRolesSection}\"", roleListView);
        Assert.Contains("IsVisible=\"{Binding IsGroupChatsSection}\"", roleListView);
    }

    [Fact]
    public void InputSubsystemUsesImeAwareControlsWithoutRawKeyUpFallback()
    {
        var root = FindRepositoryRoot();
        var app = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "App.xaml"));
        var chatView = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "ChatView.xaml"));
        var chatViewCode = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "ChatView.xaml.cs"));
        var inputDialog = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "InputDialog.xaml"));
        var inputDialogCode = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "InputDialog.xaml.cs"));
        var imeTextBoxCode = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Controls", "ImeTextBox.cs"));

        Assert.Contains("input:InputMethod.IsInputMethodEnabled", app);
        Assert.Contains("<controls:ImeTextBox", chatView);
        Assert.Contains("SubmitOnEnter=\"True\"", chatView);
        Assert.Contains("SubmitRequested=\"InputBox_SubmitRequested\"", chatView);
        Assert.Contains("CommandKeyPressed=\"InputBox_CommandKeyPressed\"", chatView);
        Assert.Contains("<controls:ImeTextBox", inputDialog);
        Assert.Contains("SubmitRequested=\"InputBox_SubmitRequested\"", inputDialog);
        Assert.Contains("PART_TextPresenter", imeTextBoxCode);
        Assert.Contains("PreeditText", imeTextBoxCode);
        Assert.DoesNotContain("InputElement.KeyUpEvent", chatViewCode);
        Assert.DoesNotContain("InputBox_KeyDown", chatViewCode);
        Assert.DoesNotContain("InputBox_KeyDown", inputDialogCode);
    }

    [Fact]
    public void AvaloniaVersionIncludesMacOsImeFocusFix()
    {
        var root = FindRepositoryRoot();
        var packages = XDocument.Load(Path.Combine(root, "Directory.Packages.props"));
        foreach (var packageName in new[]
        {
            "Avalonia", "Avalonia.Desktop", "Avalonia.Fonts.Inter", "Avalonia.Themes.Fluent"
        })
        {
            var package = Assert.Single(packages.Descendants("PackageVersion")
                .Where(element => element.Attribute("Include")?.Value == packageName));
            Assert.Equal("12.1.1", package.Attribute("Version")?.Value);
        }
    }

    [Fact]
    public void SuggestedRepliesArePlainReferenceTextWithoutInputInteraction()
    {
        var root = FindRepositoryRoot();
        var chatView = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "ChatView.xaml"));
        var chatViewModel = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "ViewModels", "ChatViewModel.cs"));

        Assert.Contains("Text=\"{Binding SuggestedRepliesText}\"", chatView);
        Assert.Contains("可参考：", chatViewModel);
        Assert.DoesNotContain("UseSuggestedReplyCommand", chatView);
        Assert.DoesNotContain("UseSuggestedReply", chatViewModel);
    }

    [Fact]
    public void SharedMemoryManagementExposesSourceRoleAndEditing()
    {
        var root = FindRepositoryRoot();
        var memoryWindow = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "MemoryManagementWindow.xaml"));

        Assert.Contains("SourceRoleText", memoryWindow);
        Assert.Contains("EditCommand", memoryWindow);
        Assert.Contains("SaveEditCommand", memoryWindow);
        Assert.Contains("清空共享记忆", memoryWindow);
    }

    [Fact]
    public void ResponseStyleAndThinkingEffortAreExposedWithMatchingBindings()
    {
        var viewModel = new SettingsViewModel(
            new MemoryConfigurationService(),
            new MemoryUiSettingsService());

        Assert.Equal(
            new[] { "沉浸式（默认）", "简洁" },
            viewModel.ResponseStyleOptions);
        Assert.Equal(
            new[] { "高（默认）", "中", "低", "关闭" },
            viewModel.ThinkingEffortOptions);

        var root = FindRepositoryRoot();
        var settingsView = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "SettingsView.xaml"));
        Assert.Contains("ResponseStyleOptions", settingsView);
        Assert.Contains("ThinkingEffortOptions", settingsView);
        Assert.Contains("ResponseStyleName", settingsView);
        Assert.Contains("ThinkingEffortName", settingsView);
        Assert.Contains("AutoReduceThinkingForShortInput", settingsView);
        Assert.Contains("ApplyRecommendedIndependentPresetCommand", settingsView);

        viewModel.ApplyRecommendedIndependentPresetCommand.Execute(null);
        Assert.False(viewModel.UseUnifiedApi);
        Assert.Equal(AiSettings.DefaultChatModel, viewModel.ChatModel);
        Assert.Equal(SettingsViewModel.AlibabaEmbeddingPreset, viewModel.EmbeddingProviderPreset);
    }

    [Fact]
    public void SecretKeysAreOnlyBoundThroughMaskingAutomationPeer()
    {
        var root = FindRepositoryRoot();
        var settingsView = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Views", "SettingsView.xaml"));
        var secretTextBox = File.ReadAllText(
            Path.Combine(root, "ChatApp.UI", "Controls", "SecretTextBox.cs"));

        Assert.Contains("Text=\"{Binding ApiKeyDisplay}\"", settingsView);
        Assert.Contains("Text=\"{Binding EmbeddingApiKeyDisplay}\"", settingsView);
        Assert.Contains("Text=\"{Binding VisionApiKeyDisplay}\"", settingsView);
        Assert.DoesNotContain("Text=\"{Binding ApiKey}\"", settingsView);
        Assert.DoesNotContain("Text=\"{Binding EmbeddingApiKey}\"", settingsView);
        Assert.DoesNotContain("Text=\"{Binding VisionApiKey}\"", settingsView);
        Assert.Contains("IValueProvider", secretTextBox);
        Assert.Contains("MaskedAutomationValue", secretTextBox);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ChatApp.sln")))
            directory = directory.Parent;
        return directory?.FullName
            ?? throw new DirectoryNotFoundException("无法定位 ChatApp 仓库根目录。");
    }

    private sealed class MemoryConfigurationService : IConfigurationService
    {
        private AiSettings settings = new();

        public Task<AiSettings> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(settings);

        public Task SaveAsync(AiSettings value, CancellationToken ct = default)
        {
            settings = value;
            return Task.CompletedTask;
        }

        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class MemoryUiSettingsService : IUiSettingsService
    {
        private UiSettings settings = new();

        public Task<UiSettings> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(settings);

        public Task SaveAsync(UiSettings value, CancellationToken ct = default)
        {
            settings = value;
            return Task.CompletedTask;
        }
    }
}
