using System.Collections.ObjectModel;
using System.ComponentModel;
using ChatApp.Core.Security;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatApp.UI.ViewModels;

public enum SecretKeyState
{
    Empty = 0,
    Configured = 1,
    Editing = 2
}

public partial class SettingsViewModel : ViewModelBase
{
    public const string NoEmbeddingPreset = "未配置";
    public const string AlibabaEmbeddingPreset = "阿里云百炼（推荐 · text-embedding-v4）";
    public const string SiliconFlowEmbeddingPreset = "SiliconFlow（Qwen3-Embedding-0.6B）";
    public const string OpenAiEmbeddingPreset = "OpenAI（text-embedding-3-small）";
    public const string CustomEmbeddingPreset = "自定义远程服务";
    public const string SecretConfiguredPlaceholder = "已配置";

    private readonly IConfigurationService _config;
    private readonly IUiSettingsService _uiConfig;
    private readonly IImageDescriptionService? _imageDescriptions;
    private readonly IApiProbeService? _apiProbe;
    private readonly KnowledgeViewModel? _knowledgeViewModel;
    private readonly IUrlLauncher? _urlLauncher;
    private readonly IEmbeddingIndexMaintenanceService? _embeddingMaintenance;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _autoSaveCts;
    private AiSettings _settings = new();
    private bool _isApplyingEmbeddingPreset;
    private bool _isApplyingVisionPreset;
    private bool _isApplyingUnifiedPreset;
    private bool _isPreparingSecretEdit;

    private static readonly HashSet<string> PersistedPropertyNames = new()
    {
        nameof(UseUnifiedApi), nameof(UnifiedPresetName),
        nameof(ApiBaseUrl), nameof(ApiKeyDisplay), nameof(ChatModel), nameof(EmbeddingModel),
        nameof(EmbeddingApiBaseUrl), nameof(EmbeddingApiKeyDisplay), nameof(ContextWindowSize),
        nameof(MemoryTopK), nameof(KnowledgeTopK), nameof(KnowledgeMinScore),
        nameof(VisionProviderPresetName), nameof(VisionProtocol), nameof(VisionApiBaseUrl),
        nameof(VisionApiKeyDisplay), nameof(VisionModel), nameof(VisionTimeoutSeconds),
        nameof(VisionMaxConcurrency), nameof(KnowledgeImageTopK), nameof(KnowledgeImageMinScore),
        nameof(KnowledgeContextCharBudget), nameof(KnowledgeNeighborRadius),
        nameof(ChatTemperature), nameof(ResponseStyleName), nameof(ThinkingEffortName),
        nameof(AutoReduceThinkingForShortInput),
        nameof(MemoryBatchSize), nameof(EnableLongTermMemory),
        nameof(EnableKnowledgeBase), nameof(EnableVoice), nameof(EnableAffinity),
        nameof(EnableContextSummarization), nameof(ContextSummaryKeepRecent),
        nameof(GroupChatMode), nameof(MaxSpeakersPerTurn), nameof(RespondToOtherAgents)
    };

    [ObservableProperty] private bool _useUnifiedApi;
    [ObservableProperty] private string _unifiedPresetName = UnifiedPresetNames.SiliconFlow;
    [ObservableProperty] private string _apiBaseUrl = string.Empty;
    [ObservableProperty] private string _apiKeyDisplay = string.Empty;
    [ObservableProperty] private SecretKeyState _apiKeyState;
    [ObservableProperty] private string _chatModel = string.Empty;
    [ObservableProperty] private string _embeddingModel = string.Empty;
    [ObservableProperty] private string _embeddingApiBaseUrl = string.Empty;
    [ObservableProperty] private string _embeddingApiKeyDisplay = string.Empty;
    [ObservableProperty] private SecretKeyState _embeddingApiKeyState;
    [ObservableProperty] private string _embeddingProviderPreset = NoEmbeddingPreset;
    [ObservableProperty] private string _visionProviderPresetName = VisionPresetNames.SiliconFlow;
    [ObservableProperty] private MultimodalApiProtocol _visionProtocol = MultimodalApiProtocol.ChatCompletions;
    [ObservableProperty] private string _visionApiBaseUrl = string.Empty;
    [ObservableProperty] private string _visionApiKeyDisplay = string.Empty;
    [ObservableProperty] private SecretKeyState _visionApiKeyState;
    [ObservableProperty] private string _visionModel = string.Empty;
    [ObservableProperty] private int _visionTimeoutSeconds = 90;
    [ObservableProperty] private int _visionMaxConcurrency = 3;
    [ObservableProperty] private int _contextWindowSize = 20;
    [ObservableProperty] private int _memoryTopK = 5;
    [ObservableProperty] private int _knowledgeTopK = 5;
    [ObservableProperty] private double _knowledgeMinScore = 0.35;
    [ObservableProperty] private int _knowledgeImageTopK = 5;
    [ObservableProperty] private double _knowledgeImageMinScore = 0.35;
    [ObservableProperty] private int _knowledgeContextCharBudget = 6000;
    [ObservableProperty] private int _knowledgeNeighborRadius = 1;
    [ObservableProperty] private double _chatTemperature = 0.65;
    [ObservableProperty] private string _responseStyleName = ResponseStyleNames.Immersive;
    [ObservableProperty] private string _thinkingEffortName = ThinkingEffortNames.High;
    [ObservableProperty] private bool _autoReduceThinkingForShortInput;
    [ObservableProperty] private int _memoryBatchSize = 3;
    [ObservableProperty] private bool _enableLongTermMemory;
    [ObservableProperty] private bool _enableKnowledgeBase;
    [ObservableProperty] private bool _enableVoice;
    [ObservableProperty] private bool _enableAffinity;
    [ObservableProperty] private GroupChatMode _groupChatMode = GroupChatMode.Hybrid;
    [ObservableProperty] private int _maxSpeakersPerTurn = 2;
    [ObservableProperty] private bool _respondToOtherAgents = true;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _providerHint = string.Empty;
    [ObservableProperty] private bool _isTestingVision;
    [ObservableProperty] private string _visionTestStatus = string.Empty;
    [ObservableProperty] private bool _isTestingChat;
    [ObservableProperty] private string _chatTestStatus = string.Empty;
    [ObservableProperty] private bool _isTestingEmbedding;
    [ObservableProperty] private string _embeddingTestStatus = string.Empty;

    // ----- 2.5 长对话摘要压缩 -----
    [ObservableProperty] private bool _enableContextSummarization;
    [ObservableProperty] private int _contextSummaryKeepRecent = 10;

    // ----- P0-07 开发者帮助入口 -----
    [ObservableProperty] private bool _isDeveloperHelpOpen;
    public IReadOnlyList<DeveloperSocial> DeveloperSocialItems { get; } = ChatApp.Core.Settings.DeveloperSocials.All;

    [ObservableProperty] private bool _areIndividualModelsEnabled = true;

    private static class VisionPresetNames
    {
        public const string Alibaba = "阿里云百炼（推荐）";
        public const string Zhipu = "智谱开放平台";
        public const string Volcengine = "火山方舟";
        public const string SiliconFlow = "SiliconFlow";
        public const string Custom = "自定义 OpenAI 兼容服务";
    }

    private static class UnifiedPresetNames
    {
        public const string SiliconFlow = "SiliconFlow（推荐 · 统一）";
        public const string Alibaba = "阿里云百炼（通义千问）";
        public const string OpenAI = "OpenAI";
        public const string Custom = "自定义";
    }

    private static class ResponseStyleNames
    {
        public const string Immersive = "沉浸式（默认）";
        public const string Concise = "简洁";
    }

    private static class ThinkingEffortNames
    {
        public const string High = "高（默认）";
        public const string Medium = "中";
        public const string Low = "低";
        public const string Off = "关闭";
    }

    /// <summary>Group-chat mode options for the settings dropdown.</summary>
    public ObservableCollection<GroupChatMode> GroupChatModeOptions { get; } = new()
    {
        GroupChatMode.RoundRobin,
        GroupChatMode.Hybrid
    };

    public ObservableCollection<string> ResponseStyleOptions { get; } = new()
    {
        ResponseStyleNames.Immersive,
        ResponseStyleNames.Concise
    };

    public ObservableCollection<string> ThinkingEffortOptions { get; } = new()
    {
        ThinkingEffortNames.High,
        ThinkingEffortNames.Medium,
        ThinkingEffortNames.Low,
        ThinkingEffortNames.Off
    };

    /// <summary>用户输入或替换 API Key 后触发：识别服务商并写入私有设置对象。</summary>
    partial void OnApiKeyDisplayChanged(string value)
    {
        if (_isLoading || _isPreparingSecretEdit) return;
        ApplySecretDisplay(value, newValue =>
        {
            _settings.ApiKey = newValue;
            ApiKeyState = string.IsNullOrWhiteSpace(newValue) ? SecretKeyState.Editing : SecretKeyState.Editing;
            if (!string.IsNullOrWhiteSpace(newValue)) DetectProviderAndApplyModel(newValue, ApiBaseUrl);
        });
    }

    partial void OnEmbeddingApiKeyDisplayChanged(string value)
    {
        if (_isLoading || _isPreparingSecretEdit) return;
        ApplySecretDisplay(value, newValue =>
        {
            _settings.EmbeddingApiKey = newValue;
            EmbeddingApiKeyState = SecretKeyState.Editing;
        });
    }

    partial void OnVisionApiKeyDisplayChanged(string value)
    {
        if (_isLoading || _isPreparingSecretEdit) return;
        ApplySecretDisplay(value, newValue =>
        {
            _settings.VisionApiKey = newValue;
            VisionApiKeyState = SecretKeyState.Editing;
        });
    }

    private static void ApplySecretDisplay(string value, Action<string> applyRaw)
    {
        var input = value ?? string.Empty;
        if (input == SecretConfiguredPlaceholder) return;
        // The user is deleting the placeholder character by character: keep the
        // persisted key until the field actually becomes empty or contains new text.
        if (SecretConfiguredPlaceholder.StartsWith(input, StringComparison.Ordinal))
            return;
        if (input.StartsWith(SecretConfiguredPlaceholder, StringComparison.Ordinal))
            input = input[SecretConfiguredPlaceholder.Length..];
        applyRaw(input.Trim());
    }

    private static string FormatSecretDisplay(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : SecretConfiguredPlaceholder;

    private static SecretKeyState ResolveSecretKeyState(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? SecretKeyState.Empty : SecretKeyState.Configured;

    /// <summary>当 ApiBaseUrl 变化时（用户从下拉选择），若已填 key 则重新识别推荐模型。</summary>
    partial void OnApiBaseUrlChanged(string value)
    {
        if (_isLoading) return;
        if (!string.IsNullOrWhiteSpace(_settings.ApiKey) && !string.IsNullOrWhiteSpace(value))
            DetectProviderAndApplyModel(_settings.ApiKey, value);
    }

    private bool _isLoading;

    /// <summary>识别规则：根据 ApiKey 前缀 + ApiBaseUrl 域名推断服务商，自动填充默认模型。</summary>
    private void DetectProviderAndApplyModel(string apiKey, string baseUrl)
    {
        if (_isApplyingUnifiedPreset) return;
        var key = (apiKey ?? string.Empty).Trim();
        var url = (baseUrl ?? string.Empty).Trim().ToLowerInvariant();

        // key 长度太短（用户还在输入中）时不触发
        if (key.Length < 8)
        {
            ProviderHint = string.Empty;
            return;
        }

        string? provider = null;
        string defaultChat = string.Empty;
        string defaultEmbed = string.Empty;
        string defaultUrl = string.Empty;

        // 规则1：基于 ApiBaseUrl 域名（最可靠）
        if (url.Contains("openai.com"))
        {
            provider = "OpenAI";
            defaultChat = "gpt-4o-mini";
            defaultEmbed = "text-embedding-3-small";
            defaultUrl = "https://api.openai.com/v1";
        }
        else if (url.Contains("deepseek.com"))
        {
            provider = "DeepSeek";
            defaultChat = AiSettings.DeepSeekOfficialChatModel;
            defaultEmbed = string.Empty;
            defaultUrl = "https://api.deepseek.com/v1";
        }
        else if (url.Contains("dashscope.aliyuncs.com") || url.Contains("dashscope"))
        {
            provider = "通义千问（DashScope）";
            defaultChat = "qwen-plus";
            defaultEmbed = "text-embedding-v3";
            defaultUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1";
        }
        else if (url.Contains("siliconflow.cn") || url.Contains("siliconflow"))
        {
            provider = "SiliconFlow";
            defaultChat = AiSettings.DefaultChatModel;
            defaultEmbed = AiSettings.DefaultEmbeddingModel;
            defaultUrl = "https://api.siliconflow.cn/v1";
        }
        // 规则2：基于 ApiKey 前缀的兜底识别（仅当 ApiBaseUrl 为空或未匹配时）
        else if (key.StartsWith("sk-proj-", StringComparison.OrdinalIgnoreCase))
        {
            provider = "OpenAI";
            defaultChat = "gpt-4o-mini";
            defaultEmbed = "text-embedding-3-small";
            defaultUrl = "https://api.openai.com/v1";
        }
        else
        {
            // 无法明确识别
            ProviderHint = "未能自动识别服务商，请手动选择 API Base URL";
            return;
        }

        // 应用：ApiBaseUrl 为空时自动填充
        if (string.IsNullOrWhiteSpace(ApiBaseUrl))
            ApiBaseUrl = defaultUrl;

        // 自动选择推荐模型（用户可随后手动修改）
        ChatModel = defaultChat;
        if (provider == "DeepSeek" && string.IsNullOrWhiteSpace(EmbeddingApiBaseUrl))
            EmbeddingModel = string.Empty;
        else if (!string.IsNullOrWhiteSpace(defaultEmbed))
            EmbeddingModel = defaultEmbed;

        if (provider == "SiliconFlow")
        {
            // SiliconFlow 统一视觉预设优先使用更快的 7B 级模型；
            // 旧的 DashScope 专用 ID 在 SiliconFlow 上会 404，需要自动纠偏。
            if (VisionModel is "qwen3-vl-flash" or "qwen3-vl-plus" or "qwen-vl-max" or "qwen2-vl-2b" ||
                string.IsNullOrWhiteSpace(VisionModel) ||
                !VisionModel.Contains('/'))
            {
                VisionProviderPresetName = VisionPresetNames.SiliconFlow;
                VisionModel = AiSettings.DefaultVisionModel;
                VisionProtocol = MultimodalApiProtocol.ChatCompletions;
            }
            else if (VisionProviderPresetName != VisionPresetNames.SiliconFlow)
            {
                VisionProviderPresetName = VisionPresetNames.SiliconFlow;
            }
            ProviderHint = "已识别为 SiliconFlow 统一API（DeepSeek-V4-Flash + Qwen3-Embedding-0.6B + Qwen3-VL-8B），单Key单端点已自动填充 ✓";
            return;
        }
        ProviderHint = provider == "DeepSeek"
            ? "已识别为 DeepSeek，推荐使用 DeepSeek V4 Flash；知识库需另配远程 Embedding API"
            : $"已识别为 {provider}，已自动选择推荐模型（可手动修改）";
    }

    public ObservableCollection<string> PresetEndpoints { get; } = new()
    {
        "https://api.siliconflow.cn/v1",
        "https://api.deepseek.com/v1",
        "https://api.openai.com/v1",
        "https://dashscope.aliyuncs.com/compatible-mode/v1"
    };

    public ObservableCollection<string> VisionProviderPresetOptions { get; } = new()
    {
        VisionPresetNames.Alibaba,
        VisionPresetNames.Zhipu,
        VisionPresetNames.Volcengine,
        VisionPresetNames.SiliconFlow,
        VisionPresetNames.Custom
    };

    public ObservableCollection<string> UnifiedPresetOptions { get; } = new()
    {
        UnifiedPresetNames.SiliconFlow,
        UnifiedPresetNames.Alibaba,
        UnifiedPresetNames.OpenAI,
        UnifiedPresetNames.Custom
    };

    public ObservableCollection<MultimodalApiProtocol> VisionProtocolOptions { get; } = new()
    {
        MultimodalApiProtocol.ChatCompletions,
        MultimodalApiProtocol.Responses
    };

    partial void OnVisionProviderPresetNameChanged(string value)
    {
        if (_isLoading || _isApplyingVisionPreset || _isApplyingUnifiedPreset) return;
        var preset = ParseVisionPreset(value);
        if (preset == VisionProviderPreset.Custom) return;
        var profile = VisionProviderProfiles.Get(preset);
        _isApplyingVisionPreset = true;
        try
        {
            VisionProtocol = profile.protocol;
            VisionApiBaseUrl = profile.baseUrl;
            VisionModel = profile.model;
            // The API key deliberately remains untouched when switching presets.
        }
        finally
        {
            _isApplyingVisionPreset = false;
        }
    }

    partial void OnUseUnifiedApiChanged(bool value)
    {
        UpdateUnifiedState();
        if (_isLoading) return;
        if (value && !_isApplyingUnifiedPreset)
            ApplyUnifiedPreset(UnifiedPresetName);
    }

    partial void OnUnifiedPresetNameChanged(string value)
    {
        if (_isLoading || _isApplyingUnifiedPreset) return;
        UpdateUnifiedState();
        if (UseUnifiedApi)
            ApplyUnifiedPreset(value);
    }

    private void UpdateUnifiedState()
    {
        AreIndividualModelsEnabled = !UseUnifiedApi || UnifiedPresetName == UnifiedPresetNames.Custom;
    }

    private void ApplyUnifiedPreset(string presetName)
    {
        if (_isApplyingUnifiedPreset) return;
        _isApplyingUnifiedPreset = true;
        try
        {
            var preset = ParseUnifiedPreset(presetName);
            if (preset == UnifiedApiPreset.Custom) return;
            var profile = UnifiedApiPresetProfiles.Get(preset);
            // Apply preset's baseUrl and models; API key stays untouched
            ApiBaseUrl = profile.baseUrl;
            ChatModel = profile.chatModel;
            EmbeddingModel = profile.embeddingModel;
            // Vision preset/model/protocol follow the unified preset's vision profile
            VisionProviderPresetName = FormatVisionPreset(profile.visionPreset);
            VisionProtocol = profile.visionProtocol;
            VisionModel = profile.visionModel;
            // Keep VisionApiBaseUrl in sync for when switching back to independent
            VisionApiBaseUrl = profile.baseUrl;
        }
        finally
        {
            _isApplyingUnifiedPreset = false;
        }
    }

    public ObservableCollection<string> CommonChatModels { get; } = new()
    {
        "deepseek-ai/DeepSeek-V4-Flash", "deepseek-v4-flash", "deepseek-v4-pro", "Qwen/Qwen3-32B", "qwen-plus", "qwen-turbo", "gpt-4o-mini", "gpt-4o"
    };

    public ObservableCollection<string> CommonEmbeddingModels { get; } = new()
    {
        "text-embedding-v4", "qwen3.7-text-embedding", "BAAI/bge-m3",
        "Qwen/Qwen3-Embedding-0.6B", "Qwen/Qwen3-Embedding-4B", "Qwen/Qwen3-Embedding-8B",
        "text-embedding-3-small", "text-embedding-3-large", "text-embedding-ada-002",
        "BAAI/bge-large-zh-v1.5"
    };

    public ObservableCollection<string> EmbeddingProviderPresets { get; } = new()
    {
        NoEmbeddingPreset,
        AlibabaEmbeddingPreset,
        SiliconFlowEmbeddingPreset,
        OpenAiEmbeddingPreset,
        CustomEmbeddingPreset
    };

    partial void OnEmbeddingProviderPresetChanged(string value)
    {
        if (_isLoading || _isApplyingEmbeddingPreset) return;

        _isApplyingEmbeddingPreset = true;
        try
        {
            switch (value)
            {
                case AlibabaEmbeddingPreset:
                    EmbeddingApiBaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1";
                    EmbeddingModel = "text-embedding-v4";
                    break;
                case SiliconFlowEmbeddingPreset:
                    EmbeddingApiBaseUrl = "https://api.siliconflow.cn/v1";
                    EmbeddingModel = AiSettings.DefaultEmbeddingModel;
                    break;
                case OpenAiEmbeddingPreset:
                    EmbeddingApiBaseUrl = "https://api.openai.com/v1";
                    EmbeddingModel = "text-embedding-3-small";
                    break;
                case NoEmbeddingPreset:
                    EmbeddingApiBaseUrl = string.Empty;
                    EmbeddingModel = string.Empty;
                    _settings.EmbeddingApiKey = string.Empty;
                    _isPreparingSecretEdit = true;
                    EmbeddingApiKeyDisplay = string.Empty;
                    EmbeddingApiKeyState = SecretKeyState.Empty;
                    _isPreparingSecretEdit = false;
                    EnableLongTermMemory = false;
                    EnableKnowledgeBase = false;
                    break;
            }
        }
        finally
        {
            _isApplyingEmbeddingPreset = false;
        }
    }

    partial void OnEmbeddingApiBaseUrlChanged(string value) => UpdateEmbeddingPresetFromFields();

    partial void OnEmbeddingModelChanged(string value) => UpdateEmbeddingPresetFromFields();

    private void UpdateEmbeddingPresetFromFields()
    {
        if (_isLoading || _isApplyingEmbeddingPreset) return;

        var detected = DetectEmbeddingPreset(EmbeddingApiBaseUrl, EmbeddingModel);
        if (EmbeddingProviderPreset == detected) return;

        _isApplyingEmbeddingPreset = true;
        try
        {
            EmbeddingProviderPreset = detected;
        }
        finally
        {
            _isApplyingEmbeddingPreset = false;
        }
    }

    private static string DetectEmbeddingPreset(string baseUrl, string model)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) && string.IsNullOrWhiteSpace(model))
            return NoEmbeddingPreset;

        var url = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        var normalizedModel = (model ?? string.Empty).Trim();
        if (url.Equals("https://dashscope.aliyuncs.com/compatible-mode/v1", StringComparison.OrdinalIgnoreCase) &&
            normalizedModel.Equals("text-embedding-v4", StringComparison.OrdinalIgnoreCase))
            return AlibabaEmbeddingPreset;
        if (url.Equals("https://api.siliconflow.cn/v1", StringComparison.OrdinalIgnoreCase) &&
            normalizedModel.Equals(AiSettings.DefaultEmbeddingModel, StringComparison.OrdinalIgnoreCase))
            return SiliconFlowEmbeddingPreset;
        if (url.Equals("https://api.openai.com/v1", StringComparison.OrdinalIgnoreCase) &&
            normalizedModel.Equals("text-embedding-3-small", StringComparison.OrdinalIgnoreCase))
            return OpenAiEmbeddingPreset;
        return CustomEmbeddingPreset;
    }

    public SettingsViewModel(
        IConfigurationService config,
        IUiSettingsService uiConfig,
        IImageDescriptionService? imageDescriptions = null,
        KnowledgeViewModel? knowledgeViewModel = null,
        IApiProbeService? apiProbe = null,
        IUrlLauncher? urlLauncher = null,
        IEmbeddingIndexMaintenanceService? embeddingMaintenance = null)
    {
        _config = config;
        _uiConfig = uiConfig;
        _imageDescriptions = imageDescriptions;
        _knowledgeViewModel = knowledgeViewModel;
        _apiProbe = apiProbe;
        _urlLauncher = urlLauncher;
        _embeddingMaintenance = embeddingMaintenance;
        PropertyChanged += OnSettingPropertyChanged;
    }

    private void OnSettingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isLoading || _isPreparingSecretEdit || e.PropertyName is null ||
            !PersistedPropertyNames.Contains(e.PropertyName))
            return;

        _autoSaveCts?.Cancel();
        _autoSaveCts?.Dispose();
        _autoSaveCts = new CancellationTokenSource();
        StatusText = "等待自动保存…";
        _ = AutoSaveAfterDelayAsync(_autoSaveCts);
    }

    private async Task AutoSaveAfterDelayAsync(CancellationTokenSource source)
    {
        try
        {
            await Task.Delay(700, source.Token);
            if (!ReferenceEquals(source, _autoSaveCts)) return;
            await SaveAsync();
        }
        catch (OperationCanceledException)
        {
            // A newer edit restarted the debounce timer.
        }
        catch (Exception ex)
        {
            StatusText = $"自动保存失败：{SafeError(ex)}";
        }
    }

    public async Task LoadAsync()
    {
        _isLoading = true;
        try
        {
            _settings = await _config.LoadAsync();
            RegisterSecrets();
            UseUnifiedApi = _settings.UseUnifiedApi;
            UnifiedPresetName = FormatUnifiedPreset(_settings.UnifiedPreset);
            if (_settings.UseUnifiedApi)
            {
                var detected = UnifiedApiPresetProfiles.Detect(_settings.ApiBaseUrl, _settings.ChatModel, _settings.EmbeddingModel);
                UnifiedPresetName = FormatUnifiedPreset(detected);
            }
            UpdateUnifiedState();
            ApiBaseUrl = _settings.ApiBaseUrl;
            ApiKeyDisplay = FormatSecretDisplay(_settings.ApiKey);
            ApiKeyState = ResolveSecretKeyState(_settings.ApiKey);
            ChatModel = _settings.ChatModel;
            EmbeddingModel = _settings.EmbeddingModel;
            EmbeddingApiBaseUrl = _settings.EmbeddingApiBaseUrl;
            EmbeddingApiKeyDisplay = FormatSecretDisplay(_settings.EmbeddingApiKey);
            EmbeddingApiKeyState = ResolveSecretKeyState(_settings.EmbeddingApiKey);
            EmbeddingProviderPreset = DetectEmbeddingPreset(
                _settings.EmbeddingApiBaseUrl, _settings.EmbeddingModel);
            VisionProviderPresetName = FormatVisionPreset(_settings.VisionProviderPreset);
            VisionProtocol = _settings.VisionProtocol;
            VisionApiBaseUrl = _settings.VisionApiBaseUrl;
            VisionApiKeyDisplay = FormatSecretDisplay(_settings.VisionApiKey);
            VisionApiKeyState = ResolveSecretKeyState(_settings.VisionApiKey);
            VisionModel = _settings.VisionModel;
            VisionTimeoutSeconds = _settings.VisionTimeoutSeconds;
            VisionMaxConcurrency = _settings.VisionMaxConcurrency;
            ContextWindowSize = _settings.ContextWindowSize;
            EnableContextSummarization = _settings.EnableContextSummarization;
            ContextSummaryKeepRecent = _settings.ContextSummaryKeepRecent;
            MemoryTopK = _settings.MemoryTopK;
            KnowledgeTopK = _settings.KnowledgeTopK;
            KnowledgeMinScore = _settings.KnowledgeMinScore;
            KnowledgeImageTopK = _settings.KnowledgeImageTopK;
            KnowledgeImageMinScore = _settings.KnowledgeImageMinScore;
            KnowledgeContextCharBudget = _settings.KnowledgeContextCharBudget;
            KnowledgeNeighborRadius = _settings.KnowledgeNeighborRadius;
            ChatTemperature = _settings.ChatTemperature;
            ResponseStyleName = FormatResponseStyle(_settings.ResponseStyle);
            ThinkingEffortName = FormatThinkingEffort(_settings.ThinkingEffort);
            AutoReduceThinkingForShortInput = _settings.AutoReduceThinkingForShortInput;
            MemoryBatchSize = 3;
            EnableLongTermMemory = _settings.EnableLongTermMemory;
            EnableKnowledgeBase = _settings.EnableKnowledgeBase;
            EnableVoice = _settings.EnableVoice;
            EnableAffinity = _settings.EnableAffinity;
            GroupChatMode = _settings.GroupChat.Mode;
            MaxSpeakersPerTurn = _settings.GroupChat.MaxSpeakersPerTurn;
            RespondToOtherAgents = _settings.GroupChat.RespondToOtherAgents;
            UpdateUnifiedState();
            StatusText = string.Empty;
            ProviderHint = string.Empty;
            VisionTestStatus = string.Empty;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task SaveAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            StatusText = "正在自动保存…";
            await SaveCoreAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"自动保存失败：{SafeError(ex)}";
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async Task<bool> SaveCoreAsync()
    {
        var previousEmbeddingProfile = EmbeddingProfile.CreateFingerprint(_settings);
        if (!RemoteApiEndpointPolicy.TryNormalize(ApiBaseUrl, out var chatEndpoint, out var chatError))
        {
            StatusText = $"自动保存失败：{chatError}";
            return false;
        }

        Uri? embeddingEndpoint = null;
        if (!UseUnifiedApi &&
            !string.IsNullOrWhiteSpace(EmbeddingApiBaseUrl) &&
            !RemoteApiEndpointPolicy.TryNormalize(EmbeddingApiBaseUrl, out embeddingEndpoint, out var embeddingError))
        {
            StatusText = $"自动保存失败：Embedding 端点{embeddingError}";
            return false;
        }

        Uri? visionEndpoint = null;
        if (!UseUnifiedApi &&
            !string.IsNullOrWhiteSpace(VisionApiBaseUrl) &&
            !RemoteApiEndpointPolicy.TryNormalizeHostedApi(VisionApiBaseUrl, out visionEndpoint, out var visionError))
        {
            StatusText = $"自动保存失败：多模态端点{visionError}";
            return false;
        }

        _settings.UseUnifiedApi = UseUnifiedApi;
        _settings.UnifiedPreset = ParseUnifiedPreset(UnifiedPresetName);
        _settings.ApiBaseUrl = chatEndpoint.ToString().TrimEnd('/');
        _settings.ChatModel = ChatModel;
        _settings.EmbeddingModel = EmbeddingModel;
        if (!UseUnifiedApi)
        {
            // In unified mode the independent endpoint/key fields are hidden and
            // ignored at runtime; keep the stored values so switching back to
            // independent mode restores the previous configuration.
            _settings.EmbeddingApiBaseUrl = embeddingEndpoint?.ToString().TrimEnd('/') ?? string.Empty;
        }
        _settings.VisionProviderPreset = ParseVisionPreset(VisionProviderPresetName);
        _settings.VisionProtocol = VisionProtocol;
        if (!UseUnifiedApi)
        {
            _settings.VisionApiBaseUrl = visionEndpoint?.ToString().TrimEnd('/') ?? string.Empty;
        }
        _settings.VisionModel = VisionModel.Trim();
        _settings.VisionTimeoutSeconds = Math.Clamp(VisionTimeoutSeconds, 10, 600);
        _settings.VisionMaxConcurrency = Math.Clamp(VisionMaxConcurrency, 1, 3);
        _settings.ContextWindowSize = Math.Clamp(ContextWindowSize, 4, 200);
        _settings.EnableContextSummarization = EnableContextSummarization;
        _settings.ContextSummaryKeepRecent = Math.Clamp(ContextSummaryKeepRecent, 2, 200);
        _settings.MemoryTopK = Math.Clamp(MemoryTopK, 1, 50);
        _settings.KnowledgeTopK = Math.Clamp(KnowledgeTopK, 1, 50);
        _settings.KnowledgeMinScore = Math.Clamp(KnowledgeMinScore, 0, 1);
        _settings.KnowledgeImageTopK = Math.Clamp(KnowledgeImageTopK, 1, 20);
        _settings.KnowledgeImageMinScore = Math.Clamp(KnowledgeImageMinScore, 0, 1);
        _settings.KnowledgeContextCharBudget = Math.Clamp(KnowledgeContextCharBudget, 200, 50_000);
        _settings.KnowledgeNeighborRadius = Math.Clamp(KnowledgeNeighborRadius, 0, 3);
        _settings.ChatTemperature = Math.Clamp(ChatTemperature, 0, 2);
        _settings.ResponseStyle = ParseResponseStyle(ResponseStyleName);
        _settings.ThinkingEffort = ParseThinkingEffort(ThinkingEffortName);
        _settings.AutoReduceThinkingForShortInput = AutoReduceThinkingForShortInput;
        _settings.MemoryBatchSize = 3;
        _settings.EnableLongTermMemory = EnableLongTermMemory;
        _settings.EnableKnowledgeBase = EnableKnowledgeBase;
        _settings.EnableVoice = EnableVoice;
        _settings.EnableAffinity = EnableAffinity;
        _settings.GroupChat.Mode = GroupChatMode;
        _settings.GroupChat.MaxSpeakersPerTurn = Math.Clamp(MaxSpeakersPerTurn, 1, 20);
        _settings.GroupChat.RespondToOtherAgents = RespondToOtherAgents;

        await _config.SaveAsync(_settings);
        RegisterSecrets();
        var nextEmbeddingProfile = EmbeddingProfile.CreateFingerprint(_settings);
        if (_embeddingMaintenance is not null &&
            !string.Equals(previousEmbeddingProfile, nextEmbeddingProfile, StringComparison.Ordinal))
        {
            await _embeddingMaintenance.MarkPendingAsync(nextEmbeddingProfile, CancellationToken.None);
            _ = _embeddingMaintenance.RebuildPendingAsync();
        }
        _isPreparingSecretEdit = true;
        ApiKeyDisplay = FormatSecretDisplay(_settings.ApiKey);
        ApiKeyState = ResolveSecretKeyState(_settings.ApiKey);
        EmbeddingApiKeyDisplay = FormatSecretDisplay(_settings.EmbeddingApiKey);
        EmbeddingApiKeyState = ResolveSecretKeyState(_settings.EmbeddingApiKey);
        VisionApiKeyDisplay = FormatSecretDisplay(_settings.VisionApiKey);
        VisionApiKeyState = ResolveSecretKeyState(_settings.VisionApiKey);
        _isPreparingSecretEdit = false;
        if (_settings.EnableKnowledgeBase &&
            !string.IsNullOrWhiteSpace(_settings.EmbeddingModel) &&
            !string.IsNullOrWhiteSpace(_settings.ResolveEmbeddingApiKey()))
        {
            _ = _knowledgeViewModel?.ImportBundledKnowledgeAsync();
        }
        if (string.IsNullOrWhiteSpace(_settings.ApiKey) || string.IsNullOrWhiteSpace(ChatModel))
        {
            StatusText = "已自动保存；填写 API Key 和聊天模型后即可对话";
        }
        else if ((EnableLongTermMemory || EnableKnowledgeBase) &&
                 (string.IsNullOrWhiteSpace(EmbeddingModel) ||
                  (UseUnifiedApi || string.IsNullOrWhiteSpace(EmbeddingApiBaseUrl)) &&
                  chatEndpoint.Host.EndsWith("deepseek.com", StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = UseUnifiedApi
                ? "聊天配置已自动保存 ✓；当前统一端点不提供 Embedding，建议改用聚合平台或切换为三路独立模式"
                : "聊天配置已自动保存 ✓；RAG 仍需独立远程 Embedding API";
        }
        else
        {
            StatusText = "已自动保存 ✓";
        }
        return true;
    }

    /// <summary>Registers the active API keys with the log redactor (never persisted there).</summary>
    private void RegisterSecrets()
    {
        SecretRedaction.Register(_settings.ApiKey);
        SecretRedaction.Register(_settings.ResolveEmbeddingApiKey());
        SecretRedaction.Register(_settings.ResolveVisionApiKey());
    }

    [RelayCommand]
    private void ReplaceApiKey()
    {
        _isPreparingSecretEdit = true;
        ApiKeyState = SecretKeyState.Editing;
        ApiKeyDisplay = string.Empty;
        _isPreparingSecretEdit = false;
    }

    [RelayCommand]
    private void ReplaceEmbeddingApiKey()
    {
        _isPreparingSecretEdit = true;
        EmbeddingApiKeyState = SecretKeyState.Editing;
        EmbeddingApiKeyDisplay = string.Empty;
        _isPreparingSecretEdit = false;
    }

    [RelayCommand]
    private void ReplaceVisionApiKey()
    {
        _isPreparingSecretEdit = true;
        VisionApiKeyState = SecretKeyState.Editing;
        VisionApiKeyDisplay = string.Empty;
        _isPreparingSecretEdit = false;
    }

    [RelayCommand]
    private async Task ClearApiKeyAsync()
    {
        _autoSaveCts?.Cancel();
        _isPreparingSecretEdit = true;
        _settings.ApiKey = string.Empty;
        ApiKeyState = SecretKeyState.Empty;
        ApiKeyDisplay = string.Empty;
        _isPreparingSecretEdit = false;
        await SaveAsync();
    }

    [RelayCommand]
    private async Task ClearEmbeddingApiKeyAsync()
    {
        _autoSaveCts?.Cancel();
        _isPreparingSecretEdit = true;
        _settings.EmbeddingApiKey = string.Empty;
        EmbeddingApiKeyState = SecretKeyState.Empty;
        EmbeddingApiKeyDisplay = string.Empty;
        _isPreparingSecretEdit = false;
        await SaveAsync();
    }

    [RelayCommand]
    private async Task ClearVisionApiKeyAsync()
    {
        _autoSaveCts?.Cancel();
        _isPreparingSecretEdit = true;
        _settings.VisionApiKey = string.Empty;
        VisionApiKeyState = SecretKeyState.Empty;
        VisionApiKeyDisplay = string.Empty;
        _isPreparingSecretEdit = false;
        await SaveAsync();
    }

    [RelayCommand]
    private void ApplyRecommendedIndependentPreset()
    {
        UseUnifiedApi = false;
        ApiBaseUrl = AiSettings.DefaultApiBaseUrl;
        ChatModel = AiSettings.DefaultChatModel;
        EmbeddingProviderPreset = AlibabaEmbeddingPreset;
        VisionProviderPresetName = VisionPresetNames.Alibaba;
        StatusText = "已应用推荐三路独立配置：SiliconFlow 聊天 + 阿里百炼 Embedding/视觉，请分别填写三个服务的 API Key。";
    }

    [RelayCommand]
    private async Task TestChatConnectionAsync()
    {
        if (_apiProbe is null)
        {
            ChatTestStatus = "连接测试服务未注册。";
            return;
        }
        IsTestingChat = true;
        ChatTestStatus = "正在发送最小聊天请求…";
        try
        {
            await _saveGate.WaitAsync();
            try
            {
                if (!await SaveCoreAsync())
                {
                    ChatTestStatus = StatusText;
                    return;
                }
            }
            finally { _saveGate.Release(); }
            var result = await _apiProbe.TestChatAsync();
            ChatTestStatus = result.IsSuccess ? result.Message : $"连接失败：{result.Message}";
        }
        catch (Exception ex)
        {
            ChatTestStatus = $"连接失败：{SafeError(ex)}";
        }
        finally
        {
            IsTestingChat = false;
        }
    }

    [RelayCommand]
    private async Task TestEmbeddingConnectionAsync()
    {
        if (_apiProbe is null)
        {
            EmbeddingTestStatus = "连接测试服务未注册。";
            return;
        }
        IsTestingEmbedding = true;
        EmbeddingTestStatus = "正在发送最小 Embedding 请求…";
        try
        {
            await _saveGate.WaitAsync();
            try
            {
                if (!await SaveCoreAsync())
                {
                    EmbeddingTestStatus = StatusText;
                    return;
                }
            }
            finally { _saveGate.Release(); }
            var result = await _apiProbe.TestEmbeddingAsync();
            EmbeddingTestStatus = result.IsSuccess ? result.Message : $"连接失败：{result.Message}";
        }
        catch (Exception ex)
        {
            EmbeddingTestStatus = $"连接失败：{SafeError(ex)}";
        }
        finally
        {
            IsTestingEmbedding = false;
        }
    }

    [RelayCommand]
    private async Task TestVisionConnectionAsync()
    {
        if (_imageDescriptions is null)
        {
            VisionTestStatus = "图片识别服务未注册。";
            return;
        }

        IsTestingVision = true;
        VisionTestStatus = "正在验证鉴权、图片输入和响应解析…";
        try
        {
            await _saveGate.WaitAsync();
            try
            {
                if (!await SaveCoreAsync())
                {
                    VisionTestStatus = StatusText;
                    return;
                }
            }
            finally { _saveGate.Release(); }
            var result = await _imageDescriptions.TestConnectionAsync();
            VisionTestStatus = result.IsSuccess
                ? $"连接成功：{result.Provider} / {result.Model}"
                : $"连接失败：{result.ErrorDetail}";
        }
        catch (Exception ex)
        {
            VisionTestStatus = $"连接失败：{SafeError(ex)}";
        }
        finally
        {
            IsTestingVision = false;
        }
    }

    [RelayCommand]
    private void ShowDeveloperHelp() => IsDeveloperHelpOpen = true;

    [RelayCommand]
    private void CloseDeveloperHelp() => IsDeveloperHelpOpen = false;

    [RelayCommand]
    private async Task OpenDeveloperSocialAsync(DeveloperSocial? social)
    {
        if (social is null || string.IsNullOrWhiteSpace(social.Url)) return;
        var url = social.Url.Trim();
        if (_urlLauncher is not null)
        {
            if (await _urlLauncher.TryOpenAsync(url)) return;
        }
        await ClipboardService.CopyTextAsync(social.CopyText ?? url);
        StatusText = $"已复制：{social.Label}";
    }

    [RelayCommand]
    private async Task CopyDeveloperSocialAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        await ClipboardService.CopyTextAsync(text);
        StatusText = "已复制到剪贴板";
    }

    private static ChatResponseStyle ParseResponseStyle(string value) => value switch
    {
        ResponseStyleNames.Concise => ChatResponseStyle.Concise,
        _ => ChatResponseStyle.Immersive
    };

    private static string FormatResponseStyle(ChatResponseStyle value) => value switch
    {
        ChatResponseStyle.Concise => ResponseStyleNames.Concise,
        _ => ResponseStyleNames.Immersive
    };

    private static ChatThinkingEffort ParseThinkingEffort(string value) => value switch
    {
        ThinkingEffortNames.Medium => ChatThinkingEffort.Medium,
        ThinkingEffortNames.Low => ChatThinkingEffort.Low,
        ThinkingEffortNames.Off => ChatThinkingEffort.Off,
        _ => ChatThinkingEffort.High
    };

    private static string FormatThinkingEffort(ChatThinkingEffort value) => value switch
    {
        ChatThinkingEffort.Medium => ThinkingEffortNames.Medium,
        ChatThinkingEffort.Low => ThinkingEffortNames.Low,
        ChatThinkingEffort.Off => ThinkingEffortNames.Off,
        _ => ThinkingEffortNames.High
    };

    private static VisionProviderPreset ParseVisionPreset(string value) => value switch
    {
        VisionPresetNames.Zhipu => VisionProviderPreset.Zhipu,
        VisionPresetNames.Volcengine => VisionProviderPreset.VolcengineArk,
        VisionPresetNames.SiliconFlow => VisionProviderPreset.SiliconFlow,
        VisionPresetNames.Custom => VisionProviderPreset.Custom,
        _ => VisionProviderPreset.SiliconFlow
    };

    private static string FormatVisionPreset(VisionProviderPreset value) => value switch
    {
        VisionProviderPreset.Zhipu => VisionPresetNames.Zhipu,
        VisionProviderPreset.VolcengineArk => VisionPresetNames.Volcengine,
        VisionProviderPreset.SiliconFlow => VisionPresetNames.SiliconFlow,
        VisionProviderPreset.Custom => VisionPresetNames.Custom,
        _ => VisionPresetNames.SiliconFlow
    };

    private static UnifiedApiPreset ParseUnifiedPreset(string value) => value switch
    {
        UnifiedPresetNames.Alibaba => UnifiedApiPreset.AlibabaDashScope,
        UnifiedPresetNames.OpenAI => UnifiedApiPreset.OpenAI,
        UnifiedPresetNames.Custom => UnifiedApiPreset.Custom,
        _ => UnifiedApiPreset.SiliconFlow
    };

    private static string FormatUnifiedPreset(UnifiedApiPreset value) => value switch
    {
        UnifiedApiPreset.AlibabaDashScope => UnifiedPresetNames.Alibaba,
        UnifiedApiPreset.OpenAI => UnifiedPresetNames.OpenAI,
        UnifiedApiPreset.Custom => UnifiedPresetNames.Custom,
        _ => UnifiedPresetNames.SiliconFlow
    };
}
