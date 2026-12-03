# ChatApp 轻量对话

ChatApp Lite 是使用远程 HTTPS 模型的单栏角色扮演应用。点击「新建」直接开始。角色和世界观可由首条消息引出，也可在「故事与角色」填写或修正。作者描写场景和动作，各角色用自己的口吻对话，用户保留台词与重大决定。

- 点击「继续说」新增一段。用「换一版」或「定向改写」为最新一段生成候选，左右切换。下一段成功写入时会确认选中的版本。
- 「幕后控制」影响下一段。未采用的候选和中断预览不进入剧情记忆。正文生成中断后可手动重试。
- 应用后台整理已确认的剧情。上下文容量不足时会显示整理进度，完成必要压缩后接续。
- 每个会话默认只检索自己的长期记忆。可显式授权其他会话的记忆并按相关性召回。联网查询需通过「本轮联网」或「查角色资料」授权。
- 会话列表支持打开、重命名和隐藏。升级前的普通对话保留在原会话供查看。升级前的作者会话继续沿用剧情。

在设置页填写模型服务商、端点、模型和 API Key。支持回填本机记住的配置，保存后可测试连接。

## 开发运行

使用由 `global.json` 指定的 .NET SDK。macOS 上运行 `./run-macos.sh`，系统会打开轻量版桌面窗口。以后也可双击 `ChatApp.UI/bin/macOS/ChatAppLite.app`。开发调试可使用下面的命令。

```sh
dotnet run --project ChatApp.UI
dotnet test ChatApp.sln
```

数据库位于系统本机应用数据目录的 `ChatAppLite/chatapp-lite.db`。可设置 `CHATAPP_LITE_DATA_DIR` 指向独立的本机目录。API Key 与设置只保存在轻量版数据库内，旧版数据由备份保留。

轻量版的提示词和记忆逻辑位于 `ChatApp.AI/Lightweight`，SQLite 存储位于 `ChatApp.Infrastructure/Lightweight`，行为测试位于 `ChatApp.Tests`。

在 Apple Silicon Mac 上运行 `./publish-macos.sh` 可构建自带 .NET 运行时的应用包。解压 Release 中的 ZIP 后打开 ChatApp Lite。应用使用本机签名，未经过 Apple 公证。
