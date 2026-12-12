# ChatApp Lite 全功能 iPhone 适配计划

> **2026-12-12 暂停执行。** 保留 iOS 启动工程和计划，等待后续恢复。启动包曾成功安装到 iPhone 17 Pro，首次启动被系统拒绝，测试安装和临时产物已清理。三端同步等后续任务尚未执行。

**目标**　用户可以在 iPhone 上独立完成轻量版 2.1.0 Beta 1 的全部操作。以 `chatgpt-mode-v2` 发布标签 `chatapp-lite-v2.1.0-beta.1` 指向的 `8facc20` 为准。下文 13 组操作均需在手机上可达，且具有相同的保存、撤销、授权和恢复效果。

**建议方案**　新增 Avalonia iOS 单视图应用，沿用现有 C# 对话、记忆、资料查询和 SQLite 逻辑。以 iOS 18 为拟定部署下限，先打通一台真机的完整收发和重启，再完成其余界面。所有复选框均为待实施工作。

**交付边界**　首个验收件为签名的 iPhone Release 测试包及逐项结果。手机使用独立本机库，旧版兼容以合成数据验证。桌面历史搬到手机、跨设备同步和公开上架需要另定范围。当前计划依据 [轻量版说明](../../../README.md)、[发布记录](../../../CHANGELOG.md) 和实际入口制定。

## 一、手机上怎样使用

打开应用进入会话列表。点「新建」直接写第一句话。聊天页顶部显示返回、可收缩的标题、时间和更多操作，中间留给可选择的正文，底部固定输入栏。日常发送、停止和切换候选都有可见按钮。表单可滚动，复杂操作使用整页或底部面板，向下关闭与点取消具有相同效果。

| 编号 | Beta 能力 | iPhone 入口 | 逐项验收 |
|---|---|---|---|
| F01 | 会话管理与历史 | 列表、新建、行菜单、归档页 | 数量、空状态、打开、切换、重命名、归档均可用。归档会话只读。升级前普通消息在原会话标为只读并排除出上下文，旧作者剧情可接续。 |
| F02 | 自动拟题与时间副标题 | 列表和聊天标题 | 改名、切版、编辑和撤回后核对显示。迟到结果不能覆盖手动标题或写入归档。重启后每代标题累计最多两次尝试。 |
| F03 | 模型配置与测试连接 | 设置 → 远程 API | 保留 DeepSeek、硅基流动、OpenAI、OpenRouter、阿里云百炼五项预设及自定义 HTTPS 端点、模型。已知密钥回填历史配置，通用格式不猜服务商。同端点可留空沿用，变更端点须重新输入。测试与保存独立。 |
| F04 | 发送、流式预览、停止、手动重试 | 多行输入栏和中断消息 | 输入上限 6000 字符。中文选词、换行不误发，连点只触发一次。失败保留草稿，重试前校验会话、修订、输入和编辑目标。半段输出不写入剧情。 |
| F05 | 阅读与动效 | 正文、收缩标题、会话切换 | 打开活跃会话定位到最新消息，归档从头阅读。用户发言与正文有区别，长按可选择复制。贴底跟随流式更新，上滑或切换键盘后保持阅读位置。检查深浅色、切换动画、按压反馈和减少动态效果。 |
| F06 | 编辑与撤回 | 最近有效用户发言的操作菜单 | 仅允许当前可编辑轮。取消恢复原草稿及对话控制状态。保存并重发成功才替换原轮，确认撤回同时处理对应回复，后续请求排除失效内容。 |
| F07 | 续写与回复版本 | 最新回复下方「继续说」、版本箭头、更多操作 | 支持幕后控制、换一版、定向改写、上一版／下一版及计数、撤回续写。仅最新待确认回复可改写，切版重开仍选中。下一段成功提交才确认所选版本，其他候选不进入摘要和记忆。 |
| F08 | 对话控制与本轮联网 | 输入栏旁「本轮选项」，启用状态在收起后可见 | 区分对话控制和幕后续写。联网须主动开启并填写公开角色名，作品名可选。发送消费授权，下轮、编辑、手动重试和重启均须重新授权。 |
| F09 | 故事与角色 | 顶部更多 → 故事与角色 | 首条消息可引出故事。可保存扮演身份、背景，选择推断角色，填写或移除手工设定，设置和解除「移出场景并禁止自动回归」。保留原字段长度限制。 |
| F10 | 查角色资料与来源 | 角色页「查角色资料」、候选面板、正文来源 | 保留萌娘百科和中文维基百科检索、作品和剧情阶段匹配、预览、选用、跳过及取消。角色页由用户填写设定后保存。区分空结果与失败，单源故障仍可用另一源。来源名与链接匹配，外部网站只收到公开查询词。 |
| F11 | 本地记忆维护 | 顶部更多 → 记忆 → 本会话 | 显示当前、历史、人工、锁定状态。按证据版本查看原文或提示无法定位。可纠正当前项、锁定、解锁、确认删除。删除后历史可读，旧摘要和被遗忘内容退出后续请求。 |
| F12 | 跨会话引用与撤权 | 记忆 → 只读继承、逐条选择 | 默认隔离，同名来源可区分。只取显式授权且相关的条目，继承仅一跳。关闭继承同时清除该来源逐条授权，过滤依赖已撤权材料的旧回复和候选。 |
| F13 | 剧情整理与一致性 | 会话状态提示，打开或返回时恢复 | 前台对话与摘要、记忆提取可并行。压缩失败保留游标。保留改约证据和保密约束。冲突预览不能提交，符合现有复杂轮条件才允许一次修正。 |

## 二、技术选择和约束

- **界面**　当前 [App](../../../ChatApp.UI/App.xaml.cs) 仅创建桌面窗口，[MainWindow](../../../ChatApp.UI/MainWindow.xaml) 最小宽度为 490，多个输入及选择操作依赖 `ShowDialog`。新增 `ChatApp.iOS`，通过 `ISingleViewApplicationLifetime.MainView` 承载页面栈。iOS 项目直接引用 Core、Infrastructure、AI 三个库，桌面可执行项目留在桌面构建链。SwiftUI 也能提供系统控件，但接入现有 C# 流式回调、取消和持久化需要额外桥接。本计划优先验证 Avalonia 的中文输入、文本选择和辅助功能，局部缺口先用 UIKit 补齐。[Avalonia 生命周期](https://docs.avaloniaui.net/docs/fundamentals/application-lifetimes)
- **编译**　根目录 [global.json](../../../global.json) 固定 SDK 8.0.424。手机目录单独选择 .NET 10 SDK，使用 `Avalonia.iOS 12.1.1` 和 `net10.0-ios26.0`，先设 `SupportedOSPlatformVersion=18.0`。包的编译平台与设备运行下限分开验证。用独立项目入口隔离 SDK，检查根目录的锁文件和分析器移除规则是否影响子项目。[包信息](https://www.nuget.org/packages/Avalonia.iOS/12.1.1) · [平台支持](https://docs.avaloniaui.net/docs/supported-platforms) · [部署下限](https://learn.microsoft.com/en-us/dotnet/standard/frameworks)
- **视觉**　按 [design.md](../../../design.md) 的层级与可读性原则，具体配色、字体和切角参考 Lite 实际加载的 [Endfield.xaml](../../../ChatApp.UI/Themes/Endfield.xaml)。保留黑白、信号黄、标题与正文区分。仅提取需要的资源，校正字体资源路径和控件命名空间。手机主操作热区按至少 44 × 44 pt 设计，支持安全区、字号放大、VoiceOver 和系统减少动态效果。
- **本地数据**　手机将沙盒 Application Support 下的独立路径传给 `ConversationStore(string path)`。沿用 schema v6、事务、升级前备份和旧版迁移。当前 [桌面设置存储](../../../ChatApp.Infrastructure/Lightweight/ConversationStore.cs) 会把密钥写入 SQLite。手机将当前连接信息和历史配置映射交给设备本机 Keychain，历史仅保留密钥摘要与端点、模型的映射。通过一个手机设置入口供发送、拟题、整理、探测使用。每次替换失败可读回原配置，锁定时延后读取，禁止回退为明文存储。[Apple Keychain](https://developer.apple.com/documentation/security/keychain-services)
- **后台行为**　前台允许边聊边整理。进入后台仅在系统允许的时间内收尾，到期取消并释放任务。唤醒或冷启动先读库核对最后一轮和修订，再恢复待拟题与已确认内容的整理。正文中断后由用户手动重试，数据库已提交时直接展示结果。系统可能随时挂起应用，锁屏后持续生成没有时长保证。[Apple 后台执行策略](https://developer.apple.com/documentation/backgroundtasks/choosing-background-strategies-for-your-app)

## 三、实施顺序

### P0　先证明签名真机可以跑通核心链路

- [ ] 核对工具链。本机规划时可见 SDK 8.0.424、10.0.400 和 Xcode 27.0，.NET 10 工作负载列表为空。按官方对应表选择兼容的 iOS workload 和 Xcode，记录实际 SDK、签名团队、Bundle ID 及设备系统版本。若需并存 Xcode，按项目选择工具链。[微软版本要求](https://learn.microsoft.com/en-us/dotnet/ios/troubleshooting/xcode-requirement)
- [ ] 新建 `ChatApp.iOS/global.json`、`ChatApp.iOS.csproj`、`Program.cs`、`AppDelegate.cs`、`App.xaml(.cs)`、`Info.plist` 和 `MainView.xaml(.cs)`。在根目录 `Directory.Packages.props` 增加同版本 iOS 依赖，检查 `Directory.Build.targets`。保留桌面从根目录构建的方式。
- [ ] 用合成数据和内存 HTTP 响应跑通真机 Release。覆盖数据库创建和重开、外键、备份、`json_each`、`RETURNING`、候选版本、记忆证据，以及 `RemoteChatModel` 的 Reply 流式和 Summary、Memory、Probe、Title 非流式路径。核对 SQLite 原生库、Semantic Kernel、JSON 序列化、XAML 资源在 AOT 和裁剪下的行为。
- [ ] `RemoteChatModel` 和 `LoreSearchService` 的网络注入构造函数仅向 [测试程序集](../../../ChatApp.AI/Properties/AssemblyInfo.cs) 开放。采用独立的真机验证入口，按测试程序集方式访问内部构造函数，复用传输测试的分段响应和两站模拟结果。交付包移除验证入口，再用正式构造函数核对网络和取消行为。
- [ ] **通过条件**　在真机输入中文，看到逐段更新，完成一轮后强退重开能读回原文。截断流、取消和无成功结束标志均无新增有效轮。若受阻，先定位依赖或裁剪问题，再进入页面开发。

### P1　建好手机导航、存储与所有入口的配置（F01–F03）

- [ ] 在 `ChatApp.iOS/Services/ConnectionStore.cs` 实现 `LoadSettings()`、`FindKeyProfile(string key)`、`SaveSettings(ChatConnection settings)` 的手机等价接口。复用 `ChatProvider`、`RemoteApiEndpointPolicy`、`SecretRedaction`。对同端点留空、切换端点、保存失败、锁定、无配置和重装后的初始状态逐一验证。检查合成测试密钥在数据库、备份、日志和错误提示中均无明文。
- [ ] 在 `Views/ConversationsView`、`Views/SettingsView` 与 `MainView` 接入列表、归档、重命名、配置和连接测试。用 `ConversationTitleService.GenerateAsync` 和 `ListPendingTitles()` 恢复拟题，复用已有尝试次数和代次检查。弹层返回只取消当前操作。
- [ ] **通过条件**　从空库完成配置、新建、命名、切换、归档与重启。用合成旧库连续打开两次，检查迁移、旧消息可见性、已有候选和人工命名。HTTP、本机和私网端点在输入、保存及发送环节均被拒绝。

### P2　完成聊天与作者操作（F04–F08）

- [ ] 对照 [发送入口](../../../ChatApp.UI/MainWindow.xaml.cs)、[作者操作](../../../ChatApp.UI/MainWindow.Author.cs) 和 [阅读逻辑](../../../ChatApp.UI/MainWindow.Transcript.cs)，在 `Views/ChatView`、`Views/DirectionSheet` 和 `Services/ChatSession.cs` 接入 `ChatOrchestrator(..., interactive: true)`。发送及编辑走 `StreamAsync`，续写走 `ContinueAsync`，换版与定向改写走 `RewriteAsync`，选版与撤回沿用原存储事务。
- [ ] 每次操作绑定会话 ID、修订号、目标消息和取消令牌。预览与已保存正文分开。离开页面后忽略迟到的界面回调，重入重新读库。对话输入和编辑前的草稿按会话隔离，重试清空 `TurnOptions.Lore`。
- [ ] 让输入栏随键盘与安全区调整，保留触摸滚动、正文选择、标题收缩与位置锚定。聊天页按需加载历史，禁止为每个流式片段重建全列表。
- [ ] **通过条件**　生成 A、换成 B、切回 A、重启、续写中断、重试成功。逐次断言仅 A 进入后续请求、B 不入记忆、中断不确认 A、成功只提交一次。另验取消编辑、撤回续写、过期编辑和连续点击。

### P3　完成角色、资料和全部记忆操作（F08–F13）

- [ ] 在 `Views/StoryView`、`Views/ArticlePicker` 复用 `LoreSearchService` 和 `ILoreSearch`。查询出站仅用角色和作品，剧情阶段在本机匹配。对话中单个匹配可直接引用，多个匹配由用户选择，跳过、无结果或查询失败时提示并按原故事继续。角色页始终预览后由用户选择并手动保存，关闭页面取消查询。
- [ ] 处理已发现的来源差异。当前 [查询服务](../../../ChatApp.AI/Lightweight/LoreSearchService.cs) 会返回两站内容，[桌面来源按钮](../../../ChatApp.UI/MainWindow.Author.cs) 固定标注萌娘百科。手机按实际来源显示站点、可查的许可信息与 HTTPS 链接，分别验证两站、错误主机和打开失败。
- [ ] 在 `Views/MemoryView`、`Views/MemoryEvidenceView` 绑定 `ListLocalMemoryHistory`、`CorrectLocalMemory`、`SetLocalMemoryLock`、`ForgetLocalMemory`、`SetInheritance` 和 `SetMemoryReference`。删除确认说明对摘要和旧上下文的影响。回看原文核对消息 ID 与证据版本。
- [ ] **通过条件**　用三个会话验证继承不传递、逐条授权、来源撤权、失效候选、过期异步写入和删除后重开。直接检查发给模拟模型的消息与资料站请求，确认撤权内容、未选版本、私有剧情和未授权联网均按各自边界排除。

### P4　验证中断、长会话与全功能交付（F01–F13）

- [ ] 在 `AppDelegate.cs` 与 `Services/ConversationJobs.cs` 处理前后台切换、任务过期和恢复。同一会话合并整理请求，依据 `ReadConfirmedTail`、摘要位置和 `ReadMemoryCursor` 调用 `OrganizeAsync`。重复恢复事件不得启动重复工作，延迟结果沿用原有修订及依赖检查。
- [ ] 在首字前、流式中、事务完成后界面刷新前、摘要或拟题中分别注入断网、锁屏、系统挂起和进程终止。回到前台检查消息数、所选版本、记忆游标、拟题次数与联网请求数。未提交的正文由用户决定是否重发。
- [ ] 用 30 轮合成多角色故事覆盖改约、保密、角色去向、冲突修正、记忆提取和撤权。再用 200 轮合成记录检查打开、快速上滑、键盘切换和流式追加。记录首个可见片段耗时、峰值内存、跳位与崩溃情况，区分网络等待与界面渲染时间。
- [ ] 在拟支持的最低系统和当前目标系统上各完成一次真机核验，模拟器补齐小屏、常规屏和大屏布局。检查中文输入、横竖屏、安全区、大字号、深浅色、减少动态效果和 VoiceOver。若最低系统缺设备或不兼容，将其标为待验证并报告具体阻碍。
- [ ] 用同一版本填写 F01–F13 的设备、操作、预期、实测和证据。另核对真实 HTTPS 连接、流式首字与停止、两站查询和一次正常长对话。使用独立测试账号及合成剧情。模拟验收只证明程序行为，Beta 已记录的模型准确率和速度问题单列复测。

## 四、实施时的核验入口

桌面根目录运行现有四组测试。补充中断与迟到回调、设置存取、按次授权等回归用例时，平台无关逻辑放入可由测试项目引用的库，Keychain、键盘与应用生命周期在 iOS 端验证。

```sh
dotnet test ChatApp.sln --configuration Debug --nologo
```

在新增的 `ChatApp.iOS/` 目录内执行以下命令。先确认选中了 .NET 10 并已配好兼容的工作负载及签名。模拟器命令以 Apple Silicon 为例。

```sh
dotnet --version
dotnet workload list
dotnet build ChatApp.iOS.csproj -c Debug -r iossimulator-arm64
dotnet publish ChatApp.iOS.csproj -c Release -r ios-arm64 -p:ArchiveOnBuild=true
```

复用 [传输测试](../../../ChatApp.Tests/ChatTransportTests.cs)、[对话与隔离测试](../../../ChatApp.Tests/LightweightConversationTests.cs)、[作者流程测试](../../../ChatApp.Tests/AuthorWorkflowTests.cs) 和 [标题测试](../../../ChatApp.Tests/ConversationTitleTests.cs)。桌面回归、模拟器、签名真机、真实服务四类结果分别记录。任一功能缺入口、无法恢复、发生重复提交或越权引用，均阻止全功能验收。
