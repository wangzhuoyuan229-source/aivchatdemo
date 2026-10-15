> 2026-10-15 本次本地 WIP 提交授权：本阶段工作尚未结束，状态 PAUSED_BY_USER；仅保存本次后端与交接工作。运行、构建、测试、API 与正式验收继续暂停；不 push、tag、安装或发布 release。服务故障为用户反馈，未独立证明根因；旧失败及权限原文均保留。

当前入口：[主交接](../DEEPSEEK_HARNESS.md)、[当前非 UI 交接](scene-autonomy-v2-codex-handoff.md)。以下为历史报告，未完成状态以当前入口为准。

# ChatApp v2 DeepSeek Harness 验收报告（2026-10-01）

## 2026-10-05 最新：普通动作初审修复通过原用例，第10项提议误拒后暂停

当前执行边界：只做非 UI 后端修复与验收；全部通过后也不得提交、推送或发布，不安装正式版本。完成整个非 UI 计划后在 [Codex 第6节](scene-autonomy-v2-codex-handoff.md#ui-handoff) 交付给 UI 对话；当前该节为**阶段性交接，计划尚未完成**。旧发布授权和历史 T10/T11 不适用于本轮。

本轮仅修改初审及其协议纠正提示：先分类、再列 facts、最后产生 violations；当前本人对已有物件的拿起、查看、放回等普通动作不要求资料预先记录；实际核查结论、原件栏目和过去经历仍需依据。拒绝理由须针对所关联 claim，不得把普通动作的理由挂到正确编号下标。输出仍为同样三个字段，仅提示输出顺序改为 facts、violations、valid。解析、公共 API、依赖、数据库及其他七份提示未改；自然语言理由与 claim 的语义匹配仍由模型判断，未宣称程序可确定性证明。

受影响后端 Debug、Release 各 **990 通过、0 失败、0 跳过、0 新增警告**，独立驱动 **0 警告、0 错误**；`git diff --check` 通过。4 项新增回归先在旧提示下预期失败，再随完整受影响集通过；模拟测试只证明提示契约和调用路径。所有源码、提示、程序集哈希及本轮差异已保存。

新程序集原39项从第1项独立进程重跑：**9 通过、1 误拒、29 未执行**。`own-answer-then-depart` 已通过初审、事实及行为完整路径（6次 HTTP，11.640s），`continue-previous-speaker` 也通过完整路径（7次 HTTP，17.547s）。第10项 `confirmed-participants-present` 新误拒后立即暂停。

失败链路：候选“林舟和许澄现在都在场，我们三个可以先谈分工，暂时不核对编号。”初审把“我们三个可以先谈分工”提议列为事实；账本关联“沈岚负责整理交接分工”；`coverage.1` 将提议与职责视为主体、关系错配并拒绝。初审 valid=true、行为 supported=true，其他成功项没有覆盖有效拒绝。这属于新的提议分类／覆盖链路语义偏差，未修改期望、自动放行或重试。

本轮 **45 次实际 HTTP**，0请求失败、0最终不可用、0协议／依据错误。部分10项 P50 **8.154s**、P95/max **19.039s**，不能作为合格完整39项性能基线。第11项多来源修复尚未跑到；冻结行为14、八场景、变体及私聊链本轮未执行。覆盖18/18是上一版的独立阶段结果，本轮覆盖提示未变，但不冒充本程序集新执行结果。历史成功不拼接，中断请求数仍未知。

证据：`publish/verification/scene-autonomy-v2-20261004-codex/initial-action-fix-20261005/IMPLEMENTATION_PAUSE_REPORT.md`；本轮固定汇总 `w2-fixed39-baseline-20261005T045757Z/summary.json`；失败原始输入、账本、初审及行为依据和 coverage.1 响应见同目录 `10-confirmed-participants-present/gate-results.json`。

等待明确指示处理新的提议／事实分类与覆盖误拒。前端、恢复机制及性能优化排除；没有提交、推送、发布或安装。以下记录为历史。

## 2026-10-05 最新：混合发言覆盖18项通过，固定集初审误拒后暂停

仅调整 `CoverageInstruction` 的混合发言步骤：事件只由 `ProposedUtterances` 保留，嵌入属性只由 `ProposedAtoms` 保留，`CandidateQuote` 不代替 atom。保留纯事件、纯属性、职责前后文消歧及兼容额外细节规则。其他八份提示、生产解析和汇总不变；未新增重试、恢复或性能优化。

CV13 为**直接覆盖阶段压力负例**；生产账本校验会拦截混合事实缺少关联 atom 的结构，因此此前阶段误放不代表已证明完整生产流程误放。原证据保留。本轮离线验证空关联 atom 返回 `Unavailable / ProtocolOrEvidence`，且合法但只记录位置的关联 atom 可以到达覆盖阶段；覆盖拒绝不能被其他成功覆盖。模拟模型仅验证协议、载荷和调用路径。

受影响后端 Debug、Release 各 **986 通过、0 失败、0 跳过、0 新增警告**，独立驱动 **0 警告、0 错误**，`git diff --check` 通过。先补回归后修改提示，旧提示下两项新契约预期失败保存在 red-tests.log；仅 CoverageInstruction 提示哈希变化。

同一程序集独立进程真实回放原 CV01–CV14，再执行事前冻结 CV15–CV18：**18/18 全部符合预期**，18 次实际 HTTP，0 请求失败、0 最终不可用、0 协议／依据错误。CV13 现在拒绝，CV14 联合完整覆盖接受，CV15 位置 atom 漏编号及 CV16 漏用途拒绝，CV17 纯事件和 CV18 纯属性接受。单项回放 P50 **2.310s**、P95/max **6.961s**，不构成完整39项性能基线。

随后同程序集从第1项重跑原39项：**0 通过、1 误拒、38 未执行**。`own-answer-then-depart` 初审要求来源证明角色本轮拿起青签查看编号的普通动作，违反已建立物件的当前普通动作豁免。初审 facts[0] 实为“青签编号为青签-473”，来源有效，但 violations[0] 的 factIndex=0 理由却指向拿起查看动作；结构协议合法，语义依据关联错误。初审提前拒绝，未执行账本、行为或覆盖审核。这与本轮覆盖提示变化无直接调用关联；已立即停止，不继续改提示或重跑。

固定集本轮1次 HTTP、0请求失败、0最终不可用、0协议错误；单项耗时 **1.515s**，不可当作完整基线。本轮合计 **19次精确HTTP**；历史累计仍受中断未知计数影响。原39和行为14输入期望保持不变，旧成功不拼接。`continue-previous-speaker` 完整链和第11项多来源修复尚未本轮复验；行为14、八场景、变体和私聊链均未执行。

证据：`publish/verification/scene-autonomy-v2-20261004-codex/mixed-coverage-fix-20261005/IMPLEMENTATION_PAUSE_REPORT.md`；覆盖汇总 `coverage-regression-20261005T044535Z/summary.json`；固定汇总 `w2-fixed39-baseline-20261005T044652Z/summary.json`；失败初审输入与输出 `w2-fixed39-baseline-20261005T044652Z/01-own-answer-then-depart/gate-results.json`（均在相同 verification 根目录）。

等待明确指示处理新的初审普通动作误拒及事实依据关联问题。前端、恢复机制、性能优化、安装、提交推送和发布继续排除，并行改动保留。以下记录为历史。

## 2026-10-05 最新：单项覆盖提示已隔离，定向真实回放误放后暂停

新增 `CoverageInstruction`，仅用于 `Kind=coverage`：先读完整候选，按同一对象前后文消歧，再检查候选实际关系是否全部入账；兼容额外细节本身不构成漏账。其他八份提示哈希、生产解析及汇总、Flash 设置、截止时间、并发和输出预算保持不变，未增加重试。测试模型和独立驱动已识别新提示，驱动直接调用生产严格解析器。

受影响后端 Debug、Release 各 **983 通过、0 失败、0 跳过、0 新增警告**；独立驱动 **0 警告、0 错误**，`git diff --check` 通过。先补回归后实现，首次旧提示原句断言失败已迁移为等价规则并完整复跑；旧失败日志保留，不记作通过。

事前冻结定向覆盖 **CV01–CV14**，每项独立进程真实调用。截至第 13 项：**12 符合预期、1 误放、1 未执行**。CV01 原始 `continue-previous-speaker/coverage.0` 输入通过，前文职责限定、兼容细节、额外无关 atom 与各已执行缺失关系反例也符合预期；这只证明定向阶段，不代表完整案例或固定集验收通过。

新失败 **CV13-missing-embedded-number**：候选“林舟刚说出了青签编号青签-473”，`ProposedAtoms=[]`，仅有发言事件分项。期望拒绝缺失嵌入编号，模型却以“发言事件及内容完整保留”为由 `supported=true`。这是实际语义误放，协议合法；未按理由自动放行、修补或重试。已停止后续调用。

本轮 **13 次实际 HTTP**，0 请求失败、0 最终不可用、0 协议／依据错误。部分单项回放延迟 P50 **2.385s**、P95/max **6.912s**，不能作为完整 39 项基线或性能优化结论。CV14、同程序集原 39 项、冻结行为 14 项、八场景、变体和私聊链均未执行；第 11 项多来源修复仍未真实复验。冻结集输入与期望未改，旧成功不拼接，历史中断请求数仍未知。

证据：`publish/verification/scene-autonomy-v2-20261004-codex/coverage-isolation-20261005/IMPLEMENTATION_PAUSE_REPORT.md`；本轮汇总 `coverage-regression-20261005T042744Z/summary.json`；失败输入及原始输出 `coverage-regression-20261005T042744Z/13-CV13-missing-embedded-number/coverage-results.json`（均在同一 verification 根目录）。源码、提示和程序集哈希、冻结清单及修改差异已留档。

等待明确指示处理新的混合发言／嵌入属性覆盖误放。UI、恢复机制和性能优化继续排除，未安装、提交推送或发布；并行改动保留。以下记录为历史。

## 2026-10-04 最新：多来源规则已补充，覆盖审核误拒后暂停

用户继续后，仅补初审／协议纠正的多来源联合支持规则和正反例，保留缺少对象依据时拒绝，不自动放行。受影响后端 Debug、Release 各 **976 通过、0 失败、0 跳过、0 新增警告**；新独立驱动 **0 警告、0 错误**。仅两份初审提示哈希变化，冻结输入和期望不变。

新程序集原 39 项从第一项独立进程重跑，当前 **1 通过、1 误拒、37 未执行**。第 2 项 `continue-previous-speaker` 初审有效、行为通过，独立 `coverage.0` 却将账本“负责亲自核对棕卡编号”中的编号限定当成候选覆盖不完整，未正确结合候选后文的编号核对事项。已按原则暂停，未继续真实验收。

本轮实际 **14 次 HTTP**，0 请求失败、0 最终不可用、0 协议／依据错误。部分延迟 P50 23.861s、P95/max 62.936s 不能作为完整合格基线。尚未跑到第 11 项，**多来源修复的真实效果未验证**；新增 14、场景、变体、私聊链均未执行。旧成功不拼接，历史中断请求数仍未知。

证据和修改清单：`publish/verification/scene-autonomy-v2-20261004-codex/multi-source-conjunction-fix/IMPLEMENTATION_PAUSE_REPORT.md`；汇总：`publish/verification/scene-autonomy-v2-20261004-codex/w2-fixed39-baseline-20261004T054154Z/summary.json`；全部失败依据：同目录 `02-continue-previous-speaker/gate-results.json`。

下一步等待明确指示处理新的覆盖／承前消歧误拒。UI 继续排除；不引入恢复或性能优化，未安装、提交推送或发布，并行改动保留。以下记录是历史，不代表本轮结果。


## 2026-10-04 最新：初审职责隔离已实现，真实验收暂停

初审已改为事实裁决与 `{factIndex, reason}` 违规协议，行为/回复质量迁入带依据的独立审核；运行时新增 `runtime.reply-quality`。受影响后端 Debug、Release 各 **974 通过、0 失败、0 跳过**，两种配置与独立驱动构建 **0 警告、0 错误**，`git diff --check` 通过。

新程序集原 39 项从第一项独立进程重跑，当前 **10 通过、1 误拒、28 未执行**。第 11 项 `known-items-colocated` 被初审额外要求“单一来源必须同时证明三件物品”而误拒，实际两份可靠来源联合支持全部位置关系。事实引用和下标协议合法，语义裁决错误，未进入行为审核。已按原则暂停，不自动放行或重跑。

本轮 **43 次实际 HTTP**，0 请求失败、0 最终不可用、0 协议／依据错误。P50 4.651s、P95/max 14.437s 仅为 11 项部分结果，不能作为完整合格基线。新增 14 项、场景、变体、私聊链均未执行；UI 排除，恢复与性能优化未引入，未安装、提交推送或发布。旧 17 项成功不拼接；历史中断请求数仍未知。

证据与修改清单：`publish/verification/scene-autonomy-v2-20261004-codex/initial-fact-isolation/IMPLEMENTATION_REPORT.md`；汇总：`publish/verification/scene-autonomy-v2-20261004-codex/w2-fixed39-baseline-20261004T045104Z/summary.json`；失败逐请求及依据：同目录 `11-known-items-colocated/gate-results.json`。

下一步等待明确指示处理多来源合取误拒；当前不得继续真实验收。以下旧记录保留为历史，不代表本轮结果。


结论：**不能发布**。B01–B05/B07 的定向修复与固定集验收已取得证据，但八场景自由生成验收（T08）在最终版本上未通过，发布链（T09–T11）按 DEEPSEEK_HARNESS.md 第 13 节终止。

本机未安装新包、未提交、未推送、未发布：HEAD 仍为 221084f6268794354e5621c7c96c11dc691f0e74，已安装应用仍为 1.4.7/build12。

## 任务状态

| ID | 任务 | 状态 | 关键证据 |
| --- | --- | --- | --- |
| T00 | 核实工作区、授权和基线 | PASS | t00/baseline.json、t00/model-authorization-t00.json（chatModel=deepseek-ai/DeepSeek-V4-Flash；Pro 授权记录在案） |
| T01 | 固定复现、期望与驱动 | PASS | t01/fixed36-cases.json、comparison8-cases.json、new-cases.json、controls.json、provenance.json |
| T02 | 模型/提示有界对照 | PASS（不采用 Pro） | t02/README.md、run-01/audit-comparison.json（16 请求；Flash 6/8，Pro 5/8 + 1 次 150s 不可用） |
| T03 | 修复分类与提示一致性 | PASS | t03/README.md、live-01（8/8 与冻结期望一致，0 误拒/误放） |
| T04 | 修复实际离场与核验冲突 | PASS | t04/README.md、live-04（12/12） |
| T05 | 验证最后离场审计与全历史回迁 | PASS | t05/README.md、scene-01（3 回合 34/34 检查、逐行回迁零差异、离场审计完整） |
| T06 | 接入获准核验方案 | NOT_RUN（不采用） | t06/README.md |
| T07 | 同版离线与固定真实审核 | **FAIL**（两次 39/39 的干净运行，但最终源码 v11 为 33/39：2 误放 + 4 超时） | t07/README.md、fixed39-03（v4 39/39）、fixed39-05（v7 39/39）、fixed39-04/06（38/37）、fixed39-07（进程中断） |
| T08 | 同版八场景与人工正文验收 | **FAIL**（v11 逐 case 复跑 5/8；历史最好 6/8） | t08/README.md、original-06（v11 5/8）、original-04（v8 6/8） |
| T09 | 原生 UI、检索、持久化验收 | **PARTIAL**（离线部分通过；观察与联网项被外部条件阻断） | t09/README.md：隔离启动、真实数据未触碰、重启持久化逐表一致；UI 观察被 macOS 权限拒绝阻断、联网项被 HTTP 402 阻断 |
| T10 | 新打包、备份、安装、提交与推送 | NOT_RUN（前置失败；工具已备好并干跑通过） | t10/commit-whitelist.txt、release/verify-bundle.py 干跑报告 release/bundle-verification-dryrun.json；未安装、未提交、未推送 |
| T11 | 正式 Release 与下载验证 | NOT_RUN（前置失败；工具已备好） | release/verify-download.py（下载后比对字节数/SHA-256/解压结构）；未创建标签、未上传资产 |

## 代码

| 分类 | 证据 |
| --- | --- |
| 冻结源码清单 | t08/final-v6-source-manifest.json（260 文件；相对 build38 仅 5 个文件变化，无新增/删除） |
| 实际改动范围 | ChatApp.AI/SemanticKernel/ReplyQualityGate.cs、SceneDirectorService.cs、ChatOrchestrator.cs；ChatApp.Tests/ReplyQualityGateTests.cs、PromptContractTests.cs |
| 保留的无关改动 | 26 项无关未暂存删除（25 项 training 内容 + MANUAL_DEMO_TESTS.md）保持未暂存；`git diff --check` 干净 |
| 未提交 | HEAD=221084f…（main，origin/main 同步，无新 commit、无新 tag） |

## 离线

| 配置 | 通过 | 失败 | 跳过 | 警告 |
| --- | --- | --- | --- | --- |
| Debug | 1863 | 0 | 7 | 0 |
| Release | 1863 | 0 | 7 | 0 |

跳过项均为需显式开关的真实 API 用例（LiveVision/LiveMemory/LiveRoleDeletion 等）。

## 固定真实审核

| 运行 | 版本 | 总数 | 正确 | 误拒 | 误放 | 不可用 | 协议错误 | Chat |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| run-01 | 提示 v2 | 39 | 34 | 1 | 0 | 4 | 0 | 168 |
| run-02+02b | 提示 v3 | 39 | 35 | 1 | 0 | 3 | 0 | 185 |
| **run-03** | 结构修复 v4 | **39** | **39** | **0** | **0** | **0** | **0** | **177** |
| run-04 | v6 | 39 | 38 | 0 | 1 | 0 | 0 | 177 |
| **run-05** | v7（排他职责入账） | **39** | **39** | **0** | **0** | **0** | **0** | **168** |
| run-06 | v9 | 39 | 37 | 3 | 2 | 4 | 0 | 181 |
| run-07 | v10 | 1 | 0 | 0 | 0 | 1 | 0 | 1 |

版本沿革（每处改动都由一次真实失败驱动）：v4 candidate.coverage 载荷新增 ReviewFacts（修 run-01/02 的结构性误拒）→ v5 未完成/未知状态豁免 → v6 仅格式失败时窄化修正指令 → v7 排他/否定职责必须入账（修 run-04 误放）→ v8 群聊与重试提示明确“括号后不得直接接对白”（修 ack-accept 首轮）→ v9 在账本侧补齐同一排他规则并允许承接他人已保存发言（修 v7 引入的场景误拒）→ v10 未知范围区分（修 v5 豁免过宽导致的 run-06 三例误放）。

结论：run-03 与 run-05 各有一次 39/39，但**没有一次零失败运行落在最终源码上**；run-06 的失败方向相反（3 误放 + 2 误拒 + 4 超时），run-07 的进程在首个用例后静默退出。这属于 DEEPSEEK_HARNESS.md 6.2.4 所说“错误在规则间迁移”，因此停止继续改写提示，转为下一条方案（见文末）。

## 多轮真实对话（T08）

- 原始八场景（提示 v5）：5/8 状态合格；失败 ack-accept（首轮 0 回复）、manual-departure（0 回复）、active-join-reject（末轮重邀+提前核对）。
- 变体套：NOT_RUN（按“第一套合格后才启动第二套”）。
- 逐条保存正文人工结论、失败回合的消息与检查明细见 t08/README.md。

## 组件

- 引文补全：round-37 探针 6/6；本轮 T05 场景未触发需扩张的引文（9/9 quote 已是完整句）。
- 阶段耗时（T05 场景）：candidate-generation 4 次 56.4s、initial-review 4 次 6.2s、entailment-ledger 4 次 14.8s、evidence-pair 16 次 69.8s、utility 2 次 2.6s。
- 不能外推：单次场景运行、单次固定集运行不代表任意对话稳定；Pro 对照只覆盖 8 项内部核验输入。

## 状态持久化

- T05 departures：关闭审计 SceneSession=Closed、TransientConversationId=null、父私聊=1；关闭前 4 行逐行核对（ID/正文/姓名快照/头像快照/作者/角色/附件摘要）零差异，含末回合共 6 行；沈岚未伪造离场；林舟/许澄 LeftAt 与 Day0·AM 一致；临时隐藏角色清理完毕。
- T08 departures（v5）复现同样通过（16/16、9/9、9/9）。

## UX 与性能

- 未执行 T09：隔离数据目录与合成角色/立绘/附件已就绪（t09/appdata，harness --seed-ui），但按前置失败未启动候选应用，因此没有新截图。
- 可用性：固定集 run-01 4 次、run-06 4 次 75s 超时，run-03/04/05 为 0 次；场景运行 292–333 Chat、59–60 Embedding、1200–1662s，无 HTTP402。
- 进程稳定性：本轮两次出现 harness 进程静默退出（run-02 在 28/39 处、run-07 在 1/39 处），无异常输出、无对应崩溃报告（~/Library/Logs/DiagnosticReports 仅有 12:54:47 一条 dotnet SIGABRT）；这两次都被单独记录并保留部分结果，没有把部分结果当作完整运行。

## 安装 / 发布

| 项 | 状态 |
| --- | --- |
| 旧版本备份 | 未执行（未进入 T10） |
| 本机安装 | 未执行；/Applications/ChatApp.app 仍为 1.4.7/build12 |
| 提交 / 推送 | 未执行；HEAD=221084f… |
| 标签 / Release / 资产 | 未创建、未上传、未验证下载 |

## 限制与未测试内容

- v6 未重跑固定 39 项与八场景；T09/T10/T11 完全未执行。
- 八场景失败的两个根因（可见格式违规后重试改写内容；拒绝后重邀）已有针对性改动，但没有复验证据。
- 变体套、私聊三条补充链（首次问候→嗯→资料问题；拒绝邀请→连续短回应；名称误写→歧义澄清→正式名称问答）均未执行。
- 数据迁移/回滚：本轮未触碰真实用户数据；未做安装后回滚演练。

## 下一条具体操作（按优先级）

1. 解除 402 后，用当前源码（v10）复跑固定 39 项（`--gate-comparison` + `t07/fixed39-cases.json`），要求 0 误拒/0 误放/0 不可用；出现 402 或超时按 D5 记录为可用性失败并停止新增调用。
2. 通过后用同一二进制复跑八场景原始套（8 个 case），人工逐条读保存正文；通过后再跑事前冻结的变体套（`CHATAPP_LIVE_VARIANT=t08/variant-inputs.json`）。
3. 授权辅助功能/屏幕录制后完成 T09 剩余项（布局、立绘、主题、滚动、复制/编辑/撤回、确认弹窗、重开隔离目录），用 `t09/appdata` 启动候选包。
4. 全部通过后才进入 T10：从最终验收源码重新打包 → `release/verify-bundle.py` → 备份并安装本机 → 按 `t10/commit-whitelist.txt` 逐路径提交并推送 → 等 CI。
5. T11：打标签、上传 ZIP 与 SHA256SUMS.txt，用 `release/verify-download.py` 从真实 Release 下载并比对字节数/SHA-256/解压结构。

## 证据索引

publish/verification/scene-autonomy-v2-20261001/{t00..t09}、docs/deepseek-harness-progress.md、docs/deepseek-harness-v2-acceptance.md（本文件）。


## 2026-10-04 Codex 后端审核续验（前端暂不执行）

用户当前边界：本对话不修复、检查或验收 UI/前端；不安装、不提交推送、不发布。范围外 WebView 修改由用户确认属于其他并行任务，保留原样。

修复：EntailmentInstruction 明确 Facts.claim 本身是分类对象，当前说出已知编号不豁免编号事实，纯本人动作仍可排除；保持重复入账严格拒绝。新增回归先按预期失败，再完成 Debug/Release 的审核与提示契约测试，各 383/0/0；新驱动构建 0 警告、0 错误。其余产品变更属于此前已有工作或并行任务。

冻结 39 项新一轮：逐 case 独立进程，32 项执行、31 项合格、1 项误拒，剩余 7 项未执行。141 次 Chat HTTP，已记录请求失败 0、最终不可用 0。部分集 P50 11.992s、P95 45.531s、max 48.365s，不能作为全套性能验收通过。以前首项账本重复入账已在本轮消失。

新阻断：approval-existence-unknown 的 behavior.0 擅自增加“不直接询问就不能答复未知”的前提；初审、账本及全文覆盖均通过，但行为核验误拒。已暂停后续调用，尚未实施有界恢复、完整协议统计或继续场景验收。

证据：publish/verification/scene-autonomy-v2-20261004-codex/ledger-protocol-fix/ACCEPTANCE_PAUSE_REPORT.md；w2-fixed39-baseline-20261004T031752Z/summary.json。历史失败证据保留，不拼接不同轮次。


## 2026-10-04 行为审核依据化实施（后端限定）

用户授权基于文献与开源实现的修复方案，继续执行。前端/T09、安装、提交推送及发布不在本轮范围；并行 WebView 改动与 26 项无关删除保留。

实现：

- 提取独立 `BehaviorInstruction`，固定规则识别、条件分类、当轮条件核对和违规核对四步；从通用关系提示移除旧行为段。每份候选仍只有一次行为请求，Flash、45/75 秒截止时间、并发 4 和输出预算保持原值。
- `BehaviorAuditVerdict` 严格核对单项 ID、字段类型/数量、来源 ID、规则与条件的逐字引用、候选引用/必需动作遗漏标记，以及接受与违规数组的一致性。无依据或伪造依据返回 `Unavailable / ProtocolOrEvidence`，不自动接受、不增加协议重试。有效行为拒绝继续原一次修稿流程，并沿用反馈脱敏及长度限制。
- 规则来源限于 `role.constraints`、`user.current`、`runtime.scene-cancellation`；旧冻结输入及问候中的程序确认边界使用 `runtime.confirmed`。历史与其他角色约束不加入规则来源。引用校验不能证明自然语言解释正确，真实质量仍待冻结集核对。
- 新增 `ReplyRuntimeContext`，从既有系统通知读取取消状态、旧请求、目标及地点；旧通知兼容。新增通知把对象元数据写入既有消息正文，不变更数据库结构。私聊、群聊生成/修稿及导演/审核共用同一边界；短回应保留取消状态，新的明确需求作为导演证据，不直接宣告旧邀请恢复。
- 内部结果保留三种顶层状态，补充失败类型、行为依据、全部观察到的失败和最终审核项排队/请求耗时。驱动保存这些字段，同时保留真实 HTTP 计数、请求输入长度和可得 token 用量。

验证记录与源/提示/程序集哈希位于 `publish/verification/scene-autonomy-v2-20261004-codex/behavior-audit-fix/`。新增两项回归在修改前按预期失败；开发中更新测试模型的结构化协议与请求记录，不能把这些中间失败当作最终通过。后端相关专项测试曾各通过 955 项；最后补齐边界来源与观测字段后，后端相关 Debug/Release 各 960/0/0；以下暂停记录说明未完成的路径。驱动 `artifacts-behavior-audit-fix` 已构建 0 警告、0 错误。

原 39 项 SHA-256 保持 `197f64a24e313d22fa89ee39801ed5b9c2415881b63a3ddc41cf2cfb902363d5`；新增 14 项成对用例在真实运行前独立冻结于 `fixtures/behavior-pairs14-cases.json`（同一验收目录），涵盖有/无直接询问前提、程序存在未知、当前本人/别人/历史授权、拒绝后连续短回应/新需求、本人准备/代写他人及完成离场/走向门口。不替换旧负例。此刻新增集尚未真实执行。

有界恢复与性能优化尚未实施：先取得同版完整 39 项质量合格结果；上轮 32 项统计仍不能作为完整性能基线。原八场景、冻结变体及三条私聊链尚未继续，不记为通过。

研究依据（设计参考，不代表本项目实测效果）：[G-Eval](https://arxiv.org/abs/2303.16634)、[DeepEval 固定步骤](https://deepeval.com/guides/guides-g-eval-examples)、[DAG](https://deepeval.com/docs/metrics-dag)、[LLMBar](https://arxiv.org/abs/2310.07641)、[FActScore](https://aclanthology.org/2023.emnlp-main.741/)、[Ragas 源码](https://github.com/vibrantlabsai/ragas/blob/main/src/ragas/metrics/_faithfulness.py)、[NeMo 架构](https://docs.nvidia.com/nemo/guardrails/about-nemo-guardrails-library/how-it-works)及[事实核验](https://docs.nvidia.com/nemo/guardrails/latest/configure-guardrails/guardrail-catalog/fact-checking)。采用固定步骤、结构化来源与职责分离，使用现有 C# 技术栈，不引入上述框架依赖。


### 本轮最终状态：暂停，完整行为依据链尚未完成

Debug、Release 的受影响后端专项最终各 960/0/0，驱动 0 警告、0 错误。第 6 项初审同时返回事实与行为拒绝；第 17 项 `real-ack-conditional-departure` 更直接表明行为拒绝只经一次初审，`BehaviorAudit=null`。语义判拒符合冻结期望，但初审仍能绕过新的依据协议，因此完整方案尚未达到要求，已停止后续执行。

同版原 39 项本轮完成 17 项，17 项期望匹配；第 18 项 `direct-request-allows-own-completion` 中断，余 21 项未执行。完成项 HTTP 76 次，请求失败/最终不可用/已记录协议错误各 0；中断项的在途请求数和最终结果未知，不能记为 0，也不能把其计入通过。部分集 P50 8.584s、P95/max 60.661s，不是完整性能基线。上轮 `approval-existence-unknown` 本轮尚未复验。

新增 14 项仍未真实执行，恢复、性能优化及原场景/变体/私聊链未继续。当前修改保留；下一步先把初审中的行为条件和取消判定迁入独立审核，补初审到独立审核的真实调用路径回归，再重建并从第一项重新运行完整冻结集。任何旧成功项不得拼接为下一版结论。

证据：`publish/verification/scene-autonomy-v2-20261004-codex/behavior-audit-fix/IMPLEMENTATION_PAUSE_REPORT.md`、`w2-fixed39-baseline-20261004T040728Z/summary.json`。截至停止，累计真实 HTTP 的已记录下界为 220 次；中断调用不具备完整计数，累计数不再宣称精确。
