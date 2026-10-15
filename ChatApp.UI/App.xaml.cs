using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ChatApp.AI;
using ChatApp.Core.Services;
using ChatApp.Core.Security;
using ChatApp.Infrastructure;
using ChatApp.UI.Services;
using ChatApp.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatApp.UI;

public partial class App : Application
{
    private IHost? _host;

    public static IServiceProvider Services { get; private set; } = default!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override async void OnFrameworkInitializationCompleted()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Information);
                logging.AddDebug();
                logging.AddProvider(new RollingFileLoggerProvider(ChatApp.Infrastructure.Data.AppPaths.LogDir));
            })
            .ConfigureServices((_, services) =>
            {
                services.AddInfrastructure();
                services.AddChatAppAi();
                services.AddSingleton<IUrlLauncher, UrlLauncher>();
                services.AddSingleton<IDialogService, DialogService>();
                services.AddSingleton<BundledKnowledgeService>();
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<INavigation>(sp => sp.GetRequiredService<MainViewModel>());
                services.AddSingleton<ChatViewModel>();
                services.AddSingleton<RoleListViewModel>();
                services.AddSingleton<KnowledgeViewModel>();
                services.AddSingleton<SettingsViewModel>();
                services.AddSingleton<CreateRoleViewModel>();
                services.AddSingleton<CreateGroupChatViewModel>();
                services.AddSingleton<MemoryManagementViewModel>();
                services.AddSingleton<MainWindow>();
            })
            .Build();
        Services = _host.Services;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = _host.Services.GetRequiredService<MainWindow>();
            desktop.MainWindow = window;
            window.Show();

            try
            {
                await InfrastructureModule.InitializeAsync(_host.Services);
                // View-model dependencies may create the vector table. The EF
                // schema must exist before those dependencies are constructed.
                var mainViewModel = _host.Services.GetRequiredService<MainViewModel>();
                window.DataContext = mainViewModel;
                await mainViewModel.InitializeAsync();
                _ = RunBackgroundIndexingAsync(mainViewModel);
            }
            catch (Exception ex)
            {
                await _host.Services.GetRequiredService<IDialogService>()
                    .ShowErrorAsync($"初始化数据库失败：\n{UserFacingError.FromException(ex)}", "启动错误");
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunBackgroundIndexingAsync(MainViewModel mainViewModel)
    {
        if (_host is null) return;
        await _host.Services.GetRequiredService<IEmbeddingIndexMaintenanceService>().RebuildPendingAsync();
        await mainViewModel.Knowledge.ImportBundledKnowledgeAsync();
    }
}
