using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.UI.ViewModels;

namespace ChatApp.Tests;

public class SettingsAutoSaveTests
{
    [Fact]
    public void RawSecretKeysAreNotPublicBindableProperties()
    {
        var publicProperties = typeof(SettingsViewModel)
            .GetProperties()
            .Where(property => property.GetMethod?.IsPublic == true || property.SetMethod?.IsPublic == true)
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain("ApiKey", publicProperties);
        Assert.DoesNotContain("EmbeddingApiKey", publicProperties);
        Assert.DoesNotContain("VisionApiKey", publicProperties);
        Assert.Contains("ApiKeyDisplay", publicProperties);
        Assert.Contains("ApiKeyState", publicProperties);
    }

    [Fact]
    public async Task UniqueFakeKeysNeverAppearInAnyPublicViewModelString()
    {
        var fakeKeys = new[]
        {
            "sk-fake-chat-key-9c4f0e47",
            "sk-fake-embedding-key-51b2f0a3",
            "sk-fake-vision-key-77d1b6c9"
        };
        var config = new RecordingConfigurationService(new AiSettings
        {
            ApiKey = fakeKeys[0],
            EmbeddingApiKey = fakeKeys[1],
            VisionApiKey = fakeKeys[2]
        });
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        foreach (var property in typeof(SettingsViewModel).GetProperties())
        {
            if (property.PropertyType != typeof(string) ||
                property.GetMethod?.IsPublic != true)
                continue;
            var value = (string?)property.GetValue(viewModel);
            Assert.DoesNotContain(fakeKeys[0], value ?? string.Empty);
            Assert.DoesNotContain(fakeKeys[1], value ?? string.Empty);
            Assert.DoesNotContain(fakeKeys[2], value ?? string.Empty);
        }
    }


    [Fact]
    public async Task ChangingDisplayedApiKeyAutomaticallyPersistsAfterDebounce()
    {
        var config = new RecordingConfigurationService();
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        viewModel.EnableKnowledgeBase = true;
        viewModel.ApiKeyDisplay = "sk-test-autosave";

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("sk-test-autosave", saved.ApiKey);
        Assert.Equal("deepseek-ai/DeepSeek-V4-Flash", saved.ChatModel);
        Assert.True(saved.EnableKnowledgeBase);
        Assert.Contains("已自动保存", viewModel.StatusText);
        Assert.Equal(SecretKeyState.Configured, viewModel.ApiKeyState);
        Assert.Equal(SettingsViewModel.SecretConfiguredPlaceholder, viewModel.ApiKeyDisplay);
    }

    [Fact]
    public async Task AlibabaPresetFillsAndPersistsEmbeddingSettings()
    {
        var config = new RecordingConfigurationService();
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        viewModel.UseUnifiedApi = false;
        viewModel.EmbeddingApiKeyDisplay = "sk-test-bailian";
        viewModel.EmbeddingProviderPreset = SettingsViewModel.AlibabaEmbeddingPreset;

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("text-embedding-v4", saved.EmbeddingModel);
        Assert.Equal(
            "https://dashscope.aliyuncs.com/compatible-mode/v1",
            saved.EmbeddingApiBaseUrl);
        Assert.Equal("sk-test-bailian", saved.EmbeddingApiKey);
    }

    [Fact]
    public async Task SiliconFlowPresetSelectsFourBEmbeddingAndPreservesSeparateKeys()
    {
        var config = new RecordingConfigurationService(new AiSettings
        {
            UseUnifiedApi = false,
            EmbeddingModel = "custom-embedding",
            ApiKey = "test-chat-key",
            EmbeddingApiKey = "test-embedding-key",
            VisionApiKey = "test-vision-key"
        });
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        viewModel.EmbeddingProviderPreset = SettingsViewModel.SiliconFlowEmbeddingPreset;

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("Qwen/Qwen3-Embedding-4B", saved.EmbeddingModel);
        Assert.Equal("https://api.siliconflow.cn/v1", saved.EmbeddingApiBaseUrl);
        Assert.Equal("test-chat-key", saved.ApiKey);
        Assert.Equal("test-embedding-key", saved.EmbeddingApiKey);
        Assert.Equal("test-vision-key", saved.VisionApiKey);
        Assert.False(saved.UseUnifiedApi);
    }

    [Fact]
    public async Task SecretInputsShowPlaceholderButReplacePersistsNewKey()
    {
        var config = new RecordingConfigurationService(new AiSettings
        {
            ApiKey = "sk-existing-secret",
            EmbeddingApiKey = "sk-embedding-secret",
            VisionApiKey = "sk-vision-secret"
        });
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        Assert.Equal(SettingsViewModel.SecretConfiguredPlaceholder, viewModel.ApiKeyDisplay);
        Assert.Equal(SettingsViewModel.SecretConfiguredPlaceholder, viewModel.EmbeddingApiKeyDisplay);
        Assert.Equal(SettingsViewModel.SecretConfiguredPlaceholder, viewModel.VisionApiKeyDisplay);
        Assert.Equal(SecretKeyState.Configured, viewModel.ApiKeyState);

        viewModel.ReplaceApiKeyCommand.Execute(null);
        Assert.Equal(string.Empty, viewModel.ApiKeyDisplay);
        Assert.Equal(SecretKeyState.Editing, viewModel.ApiKeyState);
        viewModel.ApiKeyDisplay = "sk-replacement-secret";

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("sk-replacement-secret", saved.ApiKey);
        Assert.Equal("sk-embedding-secret", saved.EmbeddingApiKey);
        Assert.Equal("sk-vision-secret", saved.VisionApiKey);
    }

    [Fact]
    public async Task PlaceholderAutosaveNeverOverwritesConfiguredKey()
    {
        var config = new RecordingConfigurationService(new AiSettings
        {
            ApiKey = "sk-existing-secret",
            EmbeddingApiKey = "sk-embedding-secret",
            VisionApiKey = "sk-vision-secret"
        });
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        viewModel.EnableKnowledgeBase = true;

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("sk-existing-secret", saved.ApiKey);
        Assert.Equal("sk-embedding-secret", saved.EmbeddingApiKey);
        Assert.Equal("sk-vision-secret", saved.VisionApiKey);
    }

    [Fact]
    public async Task ClearSecretCommandsRemoveOnlyTheirOwnKey()
    {
        var config = new RecordingConfigurationService(new AiSettings
        {
            ApiKey = "sk-existing-secret",
            EmbeddingApiKey = "sk-embedding-secret",
            VisionApiKey = "sk-vision-secret"
        });
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        await viewModel.ClearEmbeddingApiKeyCommand.ExecuteAsync(null);

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("sk-existing-secret", saved.ApiKey);
        Assert.Equal(string.Empty, saved.EmbeddingApiKey);
        Assert.Equal("sk-vision-secret", saved.VisionApiKey);
        Assert.Equal(SecretKeyState.Empty, viewModel.EmbeddingApiKeyState);
    }

    [Fact]
    public async Task ChangingEmbeddingModelMarksReindexPending()
    {
        var initial = new AiSettings
        {
            UseUnifiedApi = true,
            ApiBaseUrl = "https://api.siliconflow.cn/v1",
            ApiKey = "sk-test",
            ChatModel = AiSettings.DefaultChatModel,
            EmbeddingModel = AiSettings.DefaultEmbeddingModel,
            VisionModel = AiSettings.DefaultVisionModel
        };
        var initialProfile = EmbeddingProfile.CreateFingerprint(initial);
        var config = new RecordingConfigurationService(initial);
        var maintenance = new RecordingEmbeddingMaintenanceService();
        var viewModel = new SettingsViewModel(
            config,
            new MemoryUiSettingsService(),
            embeddingMaintenance: maintenance);
        await viewModel.LoadAsync();

        viewModel.EmbeddingModel = "text-embedding-3-small";

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(100);
        Assert.Equal("text-embedding-3-small", saved.EmbeddingModel);
        Assert.NotNull(maintenance.MarkedProfile);
        Assert.NotEqual(initialProfile, maintenance.MarkedProfile);
        Assert.Equal(EmbeddingProfile.CreateFingerprint(saved), maintenance.MarkedProfile);
        Assert.True(maintenance.RebuildStarted);
    }


    [Fact]
    public async Task SpeedPreferencesPersistWithImmersiveAndHighDefaults()
    {
        var config = new RecordingConfigurationService();
        var viewModel = new SettingsViewModel(config, new MemoryUiSettingsService());
        await viewModel.LoadAsync();

        Assert.Equal("沉浸式（默认）", viewModel.ResponseStyleName);
        Assert.Equal("高（默认）", viewModel.ThinkingEffortName);
        Assert.False(viewModel.AutoReduceThinkingForShortInput);

        viewModel.ResponseStyleName = "简洁";
        viewModel.ThinkingEffortName = "关闭";
        viewModel.AutoReduceThinkingForShortInput = true;

        var saved = await config.Saved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(ChatResponseStyle.Concise, saved.ResponseStyle);
        Assert.Equal(ChatThinkingEffort.Off, saved.ThinkingEffort);
        Assert.True(saved.AutoReduceThinkingForShortInput);
    }

    private sealed class RecordingEmbeddingMaintenanceService : IEmbeddingIndexMaintenanceService
    {
        public event EventHandler<EmbeddingIndexProgress>? ProgressChanged { add { } remove { } }
        public string? MarkedProfile { get; private set; }
        public bool RebuildStarted { get; private set; }

        public Task RebuildPendingAsync(CancellationToken ct = default)
        {
            RebuildStarted = true;
            return Task.CompletedTask;
        }

        public Task<EmbeddingReindexState?> GetStateAsync(CancellationToken ct = default) =>
            Task.FromResult<EmbeddingReindexState?>(null);

        public Task<EmbeddingIndexProgress?> GetProgressAsync(CancellationToken ct = default) =>
            Task.FromResult<EmbeddingIndexProgress?>(null);

        public Task<EmbeddingReindexState> MarkPendingAsync(string profile, CancellationToken ct = default)
        {
            MarkedProfile = profile;
            return Task.FromResult(new EmbeddingReindexState { Profile = profile });
        }
    }


    private sealed class RecordingConfigurationService : IConfigurationService
    {
        private AiSettings _settings;

        public RecordingConfigurationService(AiSettings? initial = null) =>
            _settings = initial ?? new AiSettings();

        public TaskCompletionSource<AiSettings> Saved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AiSettings> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(_settings);

        public Task SaveAsync(AiSettings settings, CancellationToken ct = default)
        {
            _settings = settings;
            Saved.TrySetResult(settings);
            return Task.CompletedTask;
        }

        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class MemoryUiSettingsService : IUiSettingsService
    {
        private UiSettings _settings = new();
        public Task<UiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_settings);
        public Task SaveAsync(UiSettings settings, CancellationToken ct = default)
        {
            _settings = settings;
            return Task.CompletedTask;
        }
    }
}
