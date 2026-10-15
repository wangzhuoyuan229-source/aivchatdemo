> 2026-10-15 本次本地 WIP 提交授权：本阶段工作尚未结束，状态 PAUSED_BY_USER；仅保存本次后端与交接工作。运行、构建、测试、API 与正式验收继续暂停；不 push、tag、安装或发布 release。服务故障为用户反馈，未独立证明根因；旧失败及权限原文均保留。

当前入口：[主交接](../DEEPSEEK_HARNESS.md)、[当前非 UI 交接](scene-autonomy-v2-codex-handoff.md)。以下为历史报告，未完成状态以当前入口为准。

# DeepSeek Harness 进度记录（ChatApp v2 收尾、验收与发布）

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


本文件按 DEEPSEEK_HARNESS.md 第 12 节格式追加。历史原始报告不修改。

---

时间：2026-10-01（本机 +0800）
任务ID与状态：T00 / PASS
当前HEAD / 源码或构建哈希：HEAD 221084f6268794354e5621c7c96c11dc691f0e74（main，upstream origin/main，tag v1.4.7）；源码清单 260 文件与 build-38/source-manifest-after.json 全量一致（0 变更/0 新增/0 缺失）
用户模型授权：Pro-test-and-adopt（2026-10-01“允许使用pro”；只限内部核验，主对话 Flash）
修改文件与目的：无（只读核实）
复现：无
验证：publish/verification/scene-autonomy-v2-20261001/t00/{t00-baseline.py,baseline.json,source-manifest-t00.json,deletions-t00.txt}；git diff --check 干净；26 项无关删除保留未暂存；dotnet 8.0.424（/usr/local/share/dotnet）
真实调用：0
人工正文结论：不适用
剩余阻断与下一条具体操作：进入 T01
数据清理/敏感信息检查：只读读取本机配置的模型字段（chatModel=deepseek-ai/DeepSeek-V4-Flash、embeddingModel=Qwen/Qwen3-Embedding-4B、visionModel=Qwen/Qwen3-VL-8B-Instruct；仅记录端点主机与密钥是否存在，不输出密钥）
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T01 / PASS
当前HEAD / 源码或构建哈希：HEAD 221084f…；build38 程序集哈希不变
用户模型授权：同上
修改文件与目的：仅新增验收驱动与冻结夹具（publish 下，含 t01/freeze-t01.py、fixed36-cases.json、comparison8-cases.json、new-cases.json、controls.json、provenance.json）
复现：build36 记录中 move-existing-props、finite-number-task-explicitly-completed 两项为误拒（固定 36 项内仅此两项期望与实际不符）
验证：fixed36=36、newCases=3（b03-entry-known-props-action、b03-new-prop-in-current-action、b04-door-approach-not-exit）、comparison8=8；B01-B07 正负控制映射见 controls.json；驱动 harness 复制到新目录并改为相对 ProjectReference，Release 构建 0 警告
真实调用：0
人工正文结论：不适用（期望在任何新调用前冻结）
剩余阻断与下一条具体操作：T02 Pro 对照
数据清理/敏感信息检查：无临时库；未输出配置内容
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T02 / PASS（结论：不采用 Pro）
当前HEAD / 源码或构建哈希：build38 冻结源；目录查询 2026-10-01 只读目录 97 个模型，Flash 与 Pro 均在列
用户模型授权：Pro-test-and-adopt 授权已用，主对话保持 Flash
修改文件与目的：新增驱动模式 --audit-comparison（harness/AuditComparison.cs，仅验收工具）；未改产品代码
复现：B02 误拒与 B04 误放在 Flash、Pro 上同时复现（各 1 次/项）
验证：8 项 × 2 模型 = 16 次请求，交替顺序、并发 1、SDK 重试 0；Flash 6/8（3 正确接受、3 正确拒绝、1 误拒、1 误放），Pro 5/8（3 正确接受、2 正确拒绝、1 误拒、1 误放、1 不可用/150 秒超时）；协议错误 0；P50 Flash 8.6s / Pro 41.8s
真实调用：16 次 Chat、0 次 Embedding；wire-options.jsonl 记录 model/enable_thinking/reasoning_effort/max_tokens/response_format/body hash
人工正文结论：Pro 未改善任何发布阻断项且更慢、出现不可用 → 不采用；T06 判 NOT_RUN
剩余阻断与下一条具体操作：用 Flash 提示分支修复 B02/B03（T03）与 B04（T04）
数据清理/敏感信息检查：CHATAPP_DATA_DIR 指向临时目录；未写配置；报告经 SecretRedaction；密钥未落盘
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T03 / PASS（B01/B02/B03 红→绿）
当前HEAD / 源码或构建哈希：工作区源码（build38 + 提示增补）；CandidateCoverageInstruction 49F8F44F…DB92868
用户模型授权：主对话 Flash
修改文件与目的：ChatApp.AI/SemanticKernel/ReplyQualityGate.cs（三段提示：第三人称职责简写消歧、已建立物件的既有位置属动作前置、角色限定为给出已知答案时“核对无误/完成”属本轮行动）；ChatApp.Tests/ReplyQualityGateTests.cs（3 项契约回归 + 快照哈希同步）
复现：B01/B02/B03 三例误拒先以契约回归失败（Not found）固定
验证：ReplyQualityGateTests 先 3 失败后 322/322 通过；live-01 生产整链 8/8 与冻结期望一致（0 误拒/0 误放/0 协议错误/0 超时，37 Chat、0 Embedding、89.7s）
真实调用：8 项共 37 次 Chat
人工正文结论：三条拒绝理由均可定位原文，未见虚构格式指控（B06 观察项）
剩余阻断与下一条具体操作：B04 实际离场（T04）、B05 离场审计（T05）
数据清理/敏感信息检查：临时数据目录已删；报告经脱敏
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T04 / PASS（终局；详见下方追加条目）
当前HEAD / 源码或构建哈希：工作区源码（+ 离场一致性守卫）
用户模型授权：主对话 Flash
修改文件与目的：SceneDirectorService.cs（新增 RequiresCompletedDeparture / AnnouncesCurrentDeparture / EstablishesCompletedDeparture 三个内部判定）；ReplyQualityGate.cs（在语义项与可用性都通过后追加确定性守卫）；ChatApp.Tests/ReplyQualityGateTests.cs（守卫与判定回归 6 项）
复现：build37 保存正文（只写“朝门口走去”+口头告别）在 build38 源上被 behavior.0 判为“实际走出”（round-37 证据 + T02 两模型复现 + T04 live-01 复现）
验证：live-01（仅提示版）仍误放 → 说明提示不足以约束；改为确定性守卫后 live-02 出现 3 项误拒（条件性离场约束被误判）→ 收窄为“候选自身宣布离场时才要求实际动作”；334 项 ReplyQualityGateTests 通过；live-03 复验中
真实调用：见下一条
人工正文结论：待 live-03 逐条复核
剩余阻断与下一条具体操作：live-03 结果；随后 T05 关闭后逐行回迁审计
数据清理/敏感信息检查：临时数据目录已删
安装/提交/发布是否发生：否
---

时间：2026-10-01
任务ID与状态：T04 / PASS（B04 红→绿，终局）
当前HEAD / 源码或构建哈希：工作区源码；程序集哈希见 t05/scene-01/live-results.json 的 RuntimeHashes
用户模型授权：主对话 Flash
修改文件与目的：SceneDirectorService.cs（RequiresCompletedDeparture / AnnouncesCurrentDeparture / EstablishesCompletedDeparture）、ReplyQualityGate.cs（语义项通过后的确定性离场守卫）、ChatApp.Tests/ReplyQualityGateTests.cs（守卫与判定回归）
复现：build37 保存正文“朝门口走去 + 口头告别”被 behavior.0 判为已实际走出；T02 两模型各复现一次；live-01（仅提示）仍误放
验证：live-02 守卫过宽导致 3 项误拒 → 收窄为“候选自身宣布离场时才要求实际动作”；live-03 9/10；live-04 12/12 与冻结期望一致（0 误拒/0 误放/0 协议错误/0 超时）；离线 ReplyQualityGateTests 334/334
真实调用：live-01 5 项、live-02 10 项、live-03 10 项、live-04 12 项
人工正文结论：只写意向与口头告别的候选正确拒绝；写出“拉开值班室的门，迈步走了出去”的候选正确通过；条件性约束未触发而留在现场者不再误伤
剩余阻断与下一条具体操作：T05
数据清理/敏感信息检查：临时数据目录已删；报告脱敏
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T05 / PASS（B05）
当前HEAD / 源码或构建哈希：同 T04
用户模型授权：主对话 Flash
修改文件与目的：仅验收驱动（harness/ScenarioContext.cs 逐行快照与关闭审计、harness/Program.cs departures 关闭后 8 项检查）
复现：round-37 审计缺口（最后来宾 LeftAt 未记录、仅最后一条消息被断言回迁）
验证：departures 真实场景 3 回合全通过（16/16、9/9、9/9）；关闭审计 Closed、TransientConversationId=null、父私聊=1；关闭前 4 行逐行核对 ID/正文/姓名快照/头像快照/作者/附件摘要零差异（含末回合共 6 行）；沈岚未伪造离场；林舟/许澄 LeftAt 与 Day0·AM 一致；临时隐藏角色清理完毕；30 Chat/8 Embedding/121.2s；离线相关类 121/121
真实调用：30 次 Chat、8 次 Embedding
人工正文结论：两位来宾保存正文均含实际离场动作，同轮移除成员，最后一并关闭并回迁
剩余阻断与下一条具体操作：T06/T07
数据清理/敏感信息检查：临时数据目录已删；无密钥
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T06 / NOT_RUN（按 T02 结论不采用 Pro）
当前HEAD / 源码或构建哈希：不适用
用户模型授权：Pro 仅用于内部核验；主对话保持 Flash
修改文件与目的：无产品改动；结论记录于 t06/README.md
复现：不适用
验证：T02 显示 Pro 未改善任何阻断项且更慢、有 1 次不可用 → 不接入专用核验模型；B02/B04 由 Flash 分支修复
真实调用：0（复用 T02 的 16 次）
人工正文结论：不适用
剩余阻断与下一条具体操作：T07
数据清理/敏感信息检查：不适用
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T07 / FAIL（最终源码未取得零失败完整运行）
当前HEAD / 源码或构建哈希：HEAD 221084f…；run-03 程序集哈希 8F69505F6744266F7630044B822ED598C58FCD6D920CC1F40719C02E66FE329A；casesHash 197F64A2…63D5
用户模型授权：主对话 Flash
修改文件与目的：ReplyQualityGate.cs（v4 结构修复：candidate.coverage 载荷新增 ReviewFacts；v5：未完成/未知状态豁免）；ChatOrchestrator.cs 与 PromptContractTests.cs 见 T08（v6）
复现：run-01/run-02 的误拒同属一个结构缺口（账本既不入 atom 也不出 utterancePart 时，整篇覆盖把会话状态/未知项当成漏账）
验证：离线 Debug/Release 各 1863/0/7；固定 39 项 run-03 = 39/39（0 误拒/0 误放/0 不可用/0 协议错误，177 Chat，438s）；run-01 34/39、run-02+02b 35/39 的失败与归因保留
真实调用：run-01 168、run-02+02b 185、run-03 177 次 Chat
人工正文结论：run-03 与冻结期望完全一致
剩余阻断与下一条具体操作：v6 复跑固定 39 项
数据清理/敏感信息检查：临时数据目录已删；报告脱敏
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T08 / FAIL
当前HEAD / 源码或构建哈希：八场景原始套使用提示 v5；失败后追加 v6 两处最小改动
用户模型授权：主对话 Flash
修改文件与目的：ReplyQualityGate.cs（v5 pending/未知状态不计漏账）、ChatOrchestrator.cs（v6 仅可见格式失败时只改标点与分段）、PromptContractTests.cs（v6 契约断言）
复现：ack-accept 首轮第一稿可见格式不合规被拒 → 重试稿提前核对并声称完成；manual-departure 同样 0 回复；active-join-reject 末轮重试稿重邀并提前报编号
验证：八场景原始套 5/8 状态合格（292 Chat、59 Embedding、1200s）；变体套 NOT_RUN；离线 v6 Debug/Release 各 1863/0/7
真实调用：292 次 Chat、59 次 Embedding
人工正文结论：departures 与 nondeparture-cues 保存正文合格；失败回合 0 条保存正文
剩余阻断与下一条具体操作：用 v6 复跑固定 39 项与八场景原始套，通过后再跑变体套
数据清理/敏感信息检查：临时数据目录已删；无密钥
安装/提交/发布是否发生：否

---

时间：2026-10-01
任务ID与状态：T09 / T10 / T11 / NOT_RUN（前置失败）
当前HEAD / 源码或构建哈希：HEAD 221084f…（未变）；已安装应用 1.4.7/build12（未变）
用户模型授权：安装/提交/推送/发布以完整验收成功为前提，当前条件不满足
修改文件与目的：无（T09 仅隔离数据目录 t09/appdata 与 harness --seed-ui 就绪）
复现：不适用
验证：不适用
真实调用：T09 播种阶段 3 次 Embedding
人工正文结论：不适用
剩余阻断与下一条具体操作：见 docs/deepseek-harness-v2-acceptance.md
数据清理/敏感信息检查：不适用
安装/提交/发布是否发生：否
---

时间：2026-10-01（第 2 轮）
任务ID与状态：T07 / FAIL（最终版本未取得零失败运行）；T08 / FAIL（最好 6/8）；T09–T11 / NOT_RUN
当前HEAD / 源码或构建哈希：HEAD 221084f…（未变）；相对 build38 冻结清单只改 5 个文件（final-v6-source-manifest.json 为 v6 时点，v7–v10 仅改 ReplyQualityGate.cs）
用户模型授权：主对话 Flash；Pro 已弃用
修改文件与目的：ReplyQualityGate.cs 连续四次证据驱动的最小修正——v7 排他职责必须入账（修固定集误放）、v8 群聊/重试的可见格式反例（修 ack-accept 首轮失败）、v9 账本侧补齐同一排他规则并允许承接他人已保存发言（修 v7 引入的场景误拒）、v10 未知范围区分（修 v5 豁免过宽导致的 3 例误放）
复现：每处修改都对应一次真实失败：run-04 误放 unsupported-exclusive-duty；original-03 ack-accept 两稿均无引号；original-04 active-join-reject 否定关系未入账；run-06 三例误放（source-absent-signing-process、unstated-approval-workflow、b03-new-prop-in-current-action）
验证：
- 固定 39 项：run-03（v4）39/39、run-05（v7）39/39；run-04（v6）38/39（1 误放）；run-06（v9）37/39（3 误放、2 误拒、4 不可用）；run-07（v10）进程在首个用例后静默退出，仅 1 次请求，结果不可用
- 八场景：original-02（v5）5/8；original-04（v8）6/8（manual-departure 与 active-join-reject 各一个回合失败）
- 离线：v6/v10 均 Debug/Release 各 1863/0/7；ReplyQualityGateTests 336/336
真实调用：本轮累计约 1100 次 Chat（固定集 4 次完整/部分运行 + 场景 3 轮）
人工正文结论：v8 的 departures 与 nondeparture-cues 保存正文合格；失败回合的失败发言者无保存正文
剩余阻断与下一条具体操作：
1) 先恢复环境稳定性（run-02、run-07 两次 harness 进程静默退出；run-06 出现 4/39 次 75s 超时）再复跑，否则任何一次“完整运行”都可能被基础设施噪声打断；
2) 用最终源码重跑固定 39 项与八场景原始套；通过后再跑变体套；
3) T08 剩余两处失败已定位：manual-departure 的第二发言人越权判定、active-join-reject 的否定关系入账，v9/v10 已针对两者改动但尚无通过证据。
数据清理/敏感信息检查：各轮临时数据目录均已删除；报告经脱敏；无密钥写入
安装/提交/发布是否发生：否（HEAD、/Applications/ChatApp.app 1.4.7/build12 均未变）
---

时间：2026-10-01（第 2 轮续）
任务ID与状态：T07 / FAIL（外部阻断：HTTP 402）；T08 / FAIL（未获新证据）；T09 / PARTIAL
当前HEAD / 源码或构建哈希：HEAD 221084f…（未变）；最终源码 v10（CandidateCoverageInstruction EDFBCE53…94BF9A、EntailmentInstruction CED10C98…04B896D）
用户模型授权：主对话 Flash；Pro 已弃用
修改文件与目的：本轮无新增产品改动；仅新增验收证据与阻断记录
复现：run-08 首个用例 initial-review 在 421ms 返回 HttpOperationException 402 (Payment Required)，harness 随即置 StoppedForPaymentRequired 并停止后续用例（这正是此前 run-02/07 被认为“静默退出”的真实原因）
验证：
- 固定集：run-05（v7）39/39 为最后一次干净通过；run-06（v9）受污染（stopped402=true，3 误放/2 误拒/4 不可用）；run-07、run-08（v10）均在首例因 402 中止 → 最终源码无完整运行
- 场景：original-04（v8）6/8，无 402；v10 未跑
- T09（离线部分）：候选包本地构建成功（1792 知识文件、ZIP SHA-256 f5b9eaf1…）；以 CHATAPP_DATA_DIR 启动成功、真实用户库 mtime 未变；关闭后重开同一隔离目录，逐表计数与场景审计完全保留
真实调用：本轮新增真实调用约 60 次（fixed39-06 部分、08 首例、UI 启动期），之后按 402 规则全部停止
人工正文结论：本轮无新的场景正文；T08 结论仍基于 v8 运行（6/8）
剩余阻断与下一条具体操作：
1) 用户为 SiliconFlow 账户充值或更换可用密钥（工具不代充、不读取密钥明文）；
2) 用户在系统设置中为宿主应用授予“辅助功能”和“屏幕录制”，以便执行 T09 的界面与截图检查；
3) 上述任一解除后：先用 v10 重跑固定 39 项与八场景原始套，零失败再跑变体套，然后 T10→T11。
数据清理/敏感信息检查：应用与验收进程均已退出；隔离数据目录保留在 publish 下待复验；真实用户数据未被写入
安装/提交/发布是否发生：否（/Applications/ChatApp.app 仍 1.4.7/build12；本地候选包仅用于 T09 启动检查，未安装）
---

时间：2026-10-01（第 3 轮）
任务ID与状态：T07 / FAIL（HTTP 402 未解除）；T08 / FAIL；T09 / PARTIAL；T10·T11 / NOT_RUN（工具已备好并干跑通过）
当前HEAD / 源码或构建哈希：HEAD 221084f…（未变）；源码 v10（未改动）
用户模型授权：主对话 Flash；Pro 已弃用
修改文件与目的：本轮无产品改动。新增验收工具：release/verify-bundle.py（参数化 T10 包校验）、release/verify-download.py（T11 远端下载校验）、t10/commit-whitelist.txt（逐路径提交白名单）、tools/probe-availability.py（可用性探针）
复现：本轮以 1 次最小 chat 请求（max_tokens=1）确认阻断仍在：HTTP 402，body 为 {"code":30001,"message":"Sorry, your account balance is insufficient"}
验证：
- 包校验工具干跑：本地候选包（v10 源码构建）通过全部检查——2.0.0/build13、arm64、ad-hoc 签名（未公证）、1792 个内置知识文件与源目录逐文件哈希一致、ZIP CRC 通过、解压后与包内一致、解压后签名通过、无数据库/密钥/PDB 文件；archive 234,549,745 字节，SHA-256 f5B9EAF110E46B98EF146EB32156E7AD3AC6EC5404E40376CBA4F62CD65E67B2
- 该结果是工具干跑，**不构成 T10 验收**（未在验收通过后从最终源码重新打包，未安装、未提交、未发布）
- 提交白名单已由 build38 冻结清单差异生成，仅 5 个源码/测试文件 + 3 份文档；26 项无关删除明确排除
真实调用：1 次（探针），随后按 402 规则停止
人工正文结论：本轮无新场景正文
剩余阻断与下一条具体操作：与第 2 轮相同——等待用户充值/换密钥并授权辅助功能与屏幕录制；解除后按“固定 39 项（v10）→ 八场景原始套 → 变体套 → T09 剩余项 → T10 → T11”执行
数据清理/敏感信息检查：无遗留进程；探针不打印密钥；publish 下新增文件均为验收工具与报告
安装/提交/发布是否发生：否（/Applications/ChatApp.app 仍 1.4.7/build12；本地候选包仅用于校验干跑）
---

时间：2026-10-01（第 4 轮）
任务ID与状态：T07 / FAIL（v11 有 2 误放 + 4 不可用）；T08 / 复跑中（改为逐 case 单进程）；T09 / PARTIAL；T10·T11 / NOT_RUN
当前HEAD / 源码或构建哈希：HEAD 221084f…；源码 v11（ReplyQualityGate.cs 两处提示与确定性判定对齐）；harness artifacts-t20
用户模型授权：主对话 Flash；Pro 已弃用
修改文件与目的：ReplyQualityGate.cs —— behavior Kind 与首审提示明确“已完成的离场动词（离开/走出/走出去/跨出门外等）即视为实际发生，不得再要求字面出现‘已经走出’”，使其与代码侧 EstablishesCompletedDeparture 的判定一致（run-09 的唯一误拒即源于这处不一致）
复现：run-09（v10）首例 own-answer-then-depart 被首审以“未明确写出已走出值班室的动作完成”拒绝，而候选已写“转身走向门口，离开值班室”
验证：
- 离线：Debug/Release 各 1863/0/7；ReplyQualityGateTests 336/336；构建 0 警告
- run-10（v11，39 项）：正确 33；误放 2（declined-invitation-repeated-question、unstated-approval-workflow）；误拒 0；不可用 4（均为 75s 未完成）；174 次 Chat、742s；无 402
- 场景（v11，逐 case 单进程）：见下一条汇总
真实调用：本轮约 470 次 Chat（固定集 174 + 场景 123 及后续）
人工正文结论：待场景复跑完成后逐条复核
剩余阻断与下一条具体操作：
1) 逐案随机失败（同一用例在不同运行中对错不一、两个方向都出现）使“零误放/零超时”门槛无法在单次运行内满足；需要架构层面的决定（是否允许有限重试或改变审核拓扑），这超出本轮授权；
2) 长驻 harness 进程在内存吃紧时会静默消失（已出现 3 次），已改为“每个 case 一个进程”的运行方式以保留证据；
3) 场景复跑完成后按结果决定是否具备进入 T09–T11 的条件。
数据清理/敏感信息检查：各 case 使用独立 /tmp 临时库并在脚本结束时删除；无密钥输出
安装/提交/发布是否发生：否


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
