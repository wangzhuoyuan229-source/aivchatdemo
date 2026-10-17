> **2026-10-18T02:06:11+08:00 本轮存储与本地接续验收通过；产品开发仍暂停。** 用户另行授权完整本地测试、必要修复和成功后的本地提交。本轮七套归档/恢复、透明压缩与文件保护验收通过；两处最小修复的当前工作区及仅叠加本轮代码的候选提交树 Debug/Release 全集均为 0 FAIL，真实 API 测试明确未启用。结果、恢复边界及准确接续队列见[本轮验收](docs/storage-maintenance-acceptance-20261018.md)。本轮源码有批准的版本变更，旧冻结批、失败和 nonce 保持封存，不自动沿用旧准入；A1/A2、F5/FR5 及后续真实阶段未恢复，不运行 UI、安装、push 或发布。下方历史记录原文完整保留。

> 2026-10-15 本次本地 WIP 提交授权：本阶段工作尚未结束，状态 PAUSED_BY_USER；仅保存本次后端与交接工作。运行、构建、测试、API 与正式验收继续暂停；不 push、tag、安装或发布 release。服务故障为用户反馈，未独立证明根因；旧失败及权限原文均保留。

# DeepSeek Harness 执行入口：ChatApp v2 收尾、验收与发布

当前仅保留本文（DeepSeek）与 [Codex 接续文档](docs/scene-autonomy-v2-codex-handoff.md) 两个交接入口。最新 [目标与授权](docs/scene-autonomy-v2-codex-handoff.md#1-目标授权终点与工作规则)、[质量与性能门槛](docs/scene-autonomy-v2-codex-handoff.md#quality-performance-gates)、[最终 UI 交接](docs/scene-autonomy-v2-codex-handoff.md#ui-handoff) 以 Codex 对应章节为准；最终 UI 交接直接写该第6节，不创建第三份交接文档。本文下方旧 T00–T11、Pro 与发布任务均为历史计划，不构成当前执行队列或授权；历史进度和验收报告继续保留。

2026-10-15 当前状态：用户明确暂缓运行，保留交接与全部证据（PAUSED_BY_USER）。

暂停记录（2026-10-15 08:12:38 UTC／北京时间16:12:38）：用户反馈“deepseek服务器今日故障”，明确要求“保留交接文档，暂缓运行”。按用户指令暂停所有运行、构建、测试、模型/API诊断及正式验收；不自动重试、不轮询服务状态、不安排自动恢复。该服务故障为用户反馈，尚未独立核验，不将其直接认定为此前失败的唯一根因。当前没有执行中的子代理任务。现有源码、未提交改动、交接入口及全部已封存批次/原始证据保持；以下为暂停前验证状态，不构成继续执行授权：strict schema候选6fa5已实施，9提示/parser/输入/Flash/High2048/共享75秒/并发4/SDK/恢复和retry不变。最终D/R各1617P0F，Full2153P2既存ReleaseBaselineF7S；测试与生产物理SHA分列。新版正式S1封存8PASS/1FAIL/24NOT_RUN、15HTTP，PP01 High及Off atom.1并发约60.4秒无headers后共享截止caller取消，FinalUnavailable1/ObservedFailures2/Protocol0；move/S2/S3未执行，S5/S6未完成。root正式入场96原bytes与全部组事后未变。按独立计划的新High exactwire120秒观察仅1logical/1HTTP，200、SDK23.147秒/native23.150秒完整返回，原parser及root全文正文PASS；逻辑c302/完整wire6aa/schema695361精确，源schema256be另列，实际UseProxy=false/标准证书/timeout300。DNS/TCP/TLS在约0.285秒前完成、内容写完0.293秒、parsedheaders23.113秒，写完至headers约22.820秒不等于服务思考时间；未见ResponseContent完成事件保留Unknown，不影响已证SDK完整。206诊断原bytes和全部组、正式96事后均未变。该独立23秒是未复现样本，不能解释原并发故障、证明deadline延长必要或恢复同版正式；SchemaEnforcementProven=false/正式credit0/ProductFixed=false，槽位已封存不重复。当前等待本项目在精确Flash模型上的有效并发/RPM/TPM及北京时间15:01–15:19异常记录；这些字段仍Unknown，未证明配额或服务事件原因。已整理本地脱敏证据包，未发送第三方。无已证产品缺陷或可核验新服务条件前，不新增High/Off/完整PP01探针，不以孤立成功或等待时间重开同版正式；不改75秒、并发4、模型、预算或retry。授权次数不设上限，但这些产品合同变更及外部额度/计费/配置仍需用户决定。原目标未完成，后续S2/S3/S5/S6不记通过。

暂停期间只保留交接与证据，不再索取控制台信息或继续排查；待用户明确要求恢复后，先核对当时服务状态、源码/运行包身份与既有授权边界，再制定接续计划。旧失败批、已消费诊断槽位和nonce不得续跑或补齐；独立诊断成功不得抵销正式失败。原目标仍未完成，S2/S3/S5/S6不记通过。

证据：[旧9aed准备](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/duty-execution-scope-candidate-20261015T053743Z/PREPARATION_REPORT.md)、[旧9aed失败封存](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/duty-execution-scope-candidate-20261015T053743Z/REPORT.md)、[职责修复分析](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/duty-execution-scope-analysis-20261015T053347Z/ANALYSIS_AND_MINIMAL_PLAN.md)、[旧36ea失败封存](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/candidate-coverage-forward-definition-20261015T045510Z/REPORT.md)、[后续S5/S6条件计划](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/s5-s6-continuation-plan-20261015T053851Z/REMAINING_NON_UI_PLAN.md)、[单次兼容诊断](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/candidate-schema-compatibility-20261015T061216Z/REPORT.md)、[格式候选执行计划](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/schema-product-plan-20261015T063120Z/PLAN.md)。 [schema preparation](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/candidate-schema-product-20261015T063543Z/PREPARATION_REPORT.md), [root admission](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/candidate-schema-product-20261015T063543Z/ROOT_ADMISSION_BEFORE/MANIFEST.json). [schema S1 sealed](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/candidate-schema-product-20261015T063543Z/REPORT.md). [completed observation](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/schema-extended-completion-20261015T070833Z/REPORT.md). [service decision](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/service-condition-decision-20261015T072755Z/DECISION.md), [safe evidence](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/service-condition-decision-20261015T072755Z/SAFE_EVIDENCE_PACK.json).
历史快照（2026-10-14 runtime-origin离线准备）：首CV18启动UNKNOWN及工具版本漂移保留封存；新独立runtime-origin修复离线完成。空key合成SQL证实Reference-only deps丢SQLite native映射，native文件并未缺失；新main/S3保留可用production-origin deps，两套SQL及bridge通过，AI/prompt与原fixture不改，不重跑已通过D/R。新nonce完整原CV18尚未实际执行，root逐项一次调用/完整reason审阅；18expected及同rawhash semanticPASS全满足才新正式33，旧15及诊断不拼。旧unknown实际调用计数仍null，当前READY脚本/freeze原字节另存且不得after-attempt修改。低代理无真实Settings/key读取或模型/HEAD/reload，产品语义修复未确认，不做UI/安装/发布。 详见 [独立runtime准备报告](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/coverage-scope-runtime-origin-20261014T143719Z/PREPARATION_REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-14 首CV18启动UNKNOWN与版本时序）：范围顺序候选离线检查已完成，但root首个真实CV18诊断CV01启动exit-6、raw缺失、实际计数null；本诊断1UNKNOWN/17NOT_RUN，停止封存不可重跑，未取得语义PASS，不进入新正式33。另已证工具版本异常：实际attempt约14:29:41Z后，执行代理14:29:59Z又改review门槛与driver-freeze；当前freeze不能冒称当时稳定版本，已保存当前bytes、初始literal重建版本及mtime/SHA，明确当时freeze hash待核。产品prompt/AI/fixtures未在此后修改；下一harness启动/依赖修复必须xhigh分析后的独立目录，不修旧nonce或补跑。旧正式15PASS/1FAIL/17NOT_RUN及其旧55源码/prompt/runtime保留；缺report不记请求0，不实际读key或发模型/HEAD/reload。 详见 [启动失败与版本时序封存](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/coverage-scope-candidate-20261014T141716Z/startup-failure-seal/REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-14 候选离线准备）：CV01职责范围误拒的最小候选离线准备完成，仅CoverageInstruction第1–2步改为先候选同对象scope消歧、固定关系再比较，未写全称不默认为全部验收；其余生产代码和8提示hash不变。RED2→GREEN13，ReplyQuality D/R各478、受影响D/R各1581通过；FullDebug2117PASS/2既存ReleaseBaselineFAIL/7外部API SKIP单列，新main/S3同AI字节、reporting bridge各8PASS。mock只验证请求/协议，不证明真实语义修复；下一门槛是root独立完整原CV18逐项reason审阅及同rawhashPASS，尚未取得18项完整PASS，不进入新正式33，不能拼旧15PASS或诊断成绩。旧正式15PASS/1FAIL/17NOT_RUN及55旧源码/prompt/runtime/fixture完整封存。低代理未实际模型/新HEAD/reload，不改输入/Flash/预算/并发/retry，不做UI/安装/发布。 详见 [候选准备报告](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/coverage-scope-candidate-20261014T141716Z/PREPARATION_REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-14 新正式S1误拒失败封存）：重载后网络预检恢复，但新同版正式S1在CV01-original-later-duty-scope有据承前职责范围误拒失败；15PASS/1FAIL/17NOT_RUN、34Chat HTTP，request failure/协议错误/FinalUnavailable/recovery均0。root已完整语义FAIL并停止封存本批，不补后17项；无效短名CV01前置拒绝且无marker/output/model，单列不计冻结case失败。S2全53/S3全19前置未满足、未运行，S5/S6未完成。下一步xhigh最小产品修复分析→low实施→新独立完整验证，不放宽Flash/输入/截止/并发/质量门槛/产品retry，不重复probe/reload，不请求次数许可。旧正式及诊断封存不拼，产品未完成。 详见 [本批失败封存报告](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/post-reload-sameversion-20261014T120823Z/REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-14 新S1执行中）：重载后新同版S1离线准备完成，root正在按原33例逐项实测并完整独立语义审阅；UTC 2026-10-14T12:16:07.084380+00:00 快照为6PASS/0FAIL/1待审/26NOT_RUN/0已启动无报告，运行/待审不记PASS，不是最终验收。新preflight绑定恢复后原HEAD1048ms404、after proxy-summary及fresh只读settingsFingerprint，无legacyHEAD；源码/DLL/fixtures同版不重build，Flash/输入/截止/并发/产品retry不变。全S1通过才当前生产DLLmove→S2全53→S3全19→S5/S6，后续未提前执行；旧正式1PASS/1FAIL/31NOT_RUN封存不拼。恢复实验不证明根因或产品已修复。 详见 [新同版准备与执行快照](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/post-reload-sameversion-20261014T120823Z/PREPARATION_HANDOFF_REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-14 恢复HEAD预检）：用户允许的一次星火当前配置重载已完成（管理8GET/1PUT204，Model0），前后RequiredUnchanged=true；自动组自然选择变化单列，目标DIRECT及手动选择/默认代理合同保持。新原HEAD1048ms HTTP404预检PASS，1HEAD/0Extra/0Unknown/0Model，不能证明旧EOF根因或产品修复。旧正式S1仍1PASS/1FAIL/31NOT_RUN，S2原53/S3原19未运行，S5/S6未完成。本恢复批全部门闩封存不重跑；下一步离线准备新同版S1clone/preflight bridge，绑定本次原HEAD、fresh只读settingsFingerprint和after proxy-summary，不发legacyHEAD、不复活旧批；随后root逐case实测+同reporthash semanticPASS前序门闩，不拼旧诊断成绩。 详见 [恢复实验实测报告](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/pc02-environment-recovery-20261014T115723Z/REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-13 等待外部重载授权）：等待外部环境重载授权（PENDING_USER_AUTHORIZATION）。审批案A为一次星火重载当前正在使用的配置/核心，可能影响全局连接；保持DNS policy、节点、持久配置和证书，不把stored config.yaml当active路径PUT。官方v1.18.9没有按域名cache失效或target DNS policy PATCH入口，全局环境重载超出当前非UI修复边界，须用户决定；用户也可自行重载。当前审批准备新增外部操作0。HEAD仍5060ms EOF，严格拨号角色仅同窗证据，不能证明坏DNS，产品未修复；正式S1仍1PASS/1FAIL/31NOT_RUN，S2原53/S3原19未运行，S5/S6未完成。授权后只一次重载、核对原合同、独立一次无凭证HEAD，成功才新同版完整门槛，失败封存不循环reload。 详见 [外部环境恢复审批案](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/pc02-dial-format-20261013T082753Z/ENVIRONMENT_RECOVERY_PLAN.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-13 dial-format实测）：新dial-format窗口采证完整、14事件，HEAD1/Extra0/Unknown0/Model0，5060ms TLS EOF失败。严格warning识别4DialDestination，与同窗4个唯一cache answer hash一致（4条日志、8个出现次数）；2IPv4 timeout、2IPv6 no route，source loopback。仅TargetMatchedWindowOnly，v1.18.9标签绑定非exact build；前批95ms系统DNS两IPv4无交集属跨batch不同时间非因果对照，不能证明坏DNS。产品未修复、根因未定，正式S1仍1PASS/1FAIL/31NOT_RUN，新S2原53/S3原19未运行，S5/S6未完成。本批封存不可重跑；下一目标DNS policy/target-only方案待xhigh分析，不改Flash/冻结输入/截止/产品retry，不做UI、安装、提交或发布。 详见 [本批实测报告](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/pc02-dial-format-20261013T082753Z/REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-13 DNS角色首批）：新独立DNS角色窗口已完整采证，HEAD1/Extra0/Unknown0/Model0，5144ms TLS EOF失败；15事件中4个cache answer角色（2IPv4/2IPv6），DIRECT拨号warning仍Unknown。独立system resolver一次95ms返回2IPv4，cache交集0不能证明坏DNS；仅TargetMatchedWindowOnly，现场core源码版本未绑定，根因未定。正式S1仍1PASS/1FAIL/31NOT_RUN，新S2原53/S3原19未运行，S5/S6未完成；预算candidate离线成绩不变。本批窗口与resolver已封存，不续跑；下一格式诊断待独立分析计划，不改Flash/冻结输入/截止/产品retry，不做UI、安装、提交或发布。 详见 [诊断实测报告](publish/verification/scene-autonomy-v2-20261004-codex/20261011-continuous-20261011T140509Z/pc02-dns-role-20261013T081655Z/REPORT.md) 和 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。

历史快照（2026-10-13 closeRound1）：同步窗口已完整捕获5067ms TLS EOF（HEAD1、Extra0、Model0）；同窗精确目标DIRECT拨号超时，但地址RoleUnknown，跨时刻系统resolver hash不同不能证明坏DNS。UTC跳跃不能算产品等待15分钟。正式S1仍1PASS/1FAIL/31NOT_RUN，新S2原53/S3原19未运行，S5/S6未完成。candidate预算修复21目标、D/R各1575及Full2111PASS通过，2既存FAIL/7SKIP单列；旧DLL+harness注入完整诊断不替代正式验收。closeRound1首窗口已失败封口，02/03未运行且不得续跑。下一精确DNS角色方案尚待制定/实施，无新可运行命令；下一步先厘清DNS/拨号地址角色，再按证据修复和新同版完整门槛推进；诊断授权持续，不放宽产品模型/输入/截止/重试，不做UI。详见 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。


历史快照（2026-10-12）：正式批仍1PASS/1FAIL/31NOT_RUN，S2/S3未运行，candidate预算patch已离线通过但PC02 UtilityOff EOF未解决。default三臂6次5PASS/1FAIL，首production EOF末成功，未解释根因；转独立production .NET阶段采证，模型/输入/45、75、25、30预算不变。根控实际执行并复核，不自动正式重启；用户持续诊断授权保留，S5/S6未完成、未做UI。详见 [当前入口](docs/scene-autonomy-v2-codex-handoff.md)。


历史快照（2026-10-12三臂准备）：candidate预算生产patch已离线通过，但同版正式33批仍为1PASS/1FAIL/31NOT_RUN：PC02 UtilityOff组件再次SSL SecureConnectionError/EOF，未取消、无响应头，根因未定。S2原53、S3原19未运行，S5/S6未完成；六次default/direct诊断仅当时未复现。独立三臂transport-shape诊断准备完成，生产/模型/输入/45、75、25、30时限不变；用户调用不限但只root显式执行，正式失败停批，不自动重启。未做UI或发布。详见 [当前交接](docs/scene-autonomy-v2-codex-handoff.md)。


历史快照（2026-10-12生产候选）：仅 SiliconFlow Flash candidate.coverage 增加 thinking_budget=2048，内部标记由policy消费；High/模型/原输入/75、25、45、30秒合同不变。离线目标21、Debug/Release各1575通过，FullDebug2111通过及2既存失败/7跳过单列；新版S1原33、S2原53、S3原19均未运行，需新同版门槛顺序，不拼旧结果。S5/S6未完成、未做UI或发布。旧诊断400/SSL历史仍保留，budget不是硬保证。详见 [当前接续入口](docs/scene-autonomy-v2-codex-handoff.md)。


历史快照（2026-10-12）：额外一次 Trace 诊断已执行并耗尽，初审 HTTP400；HTTP1、请求失败1、FinalUnavailable1、协议/Embedding/恢复0。真实响应头4238ms到达，case4334ms，无取消或SSL错误，初审无正文，未进入ledger/candidate.coverage，模型语义未知。请求正文及可见请求参数与前次成功初审一致，模型/端点冻结未变，只有通用Bad Request，根因仍未知；未改生产或请求，不称修复。两次模型诊断额度均已耗尽，新正式S2全53、S3全19均NOT_RUN，S5/S6未完成，未做UI。 详见 [最新交接](docs/scene-autonomy-v2-codex-handoff.md)。

> 2026-10-13 当前执行规则：按 `gpt-6.1-sol / xhigh` 分析 → `gpt-6.1-sol / low` 执行，子代理不递归委派。已授权任务内开发修复、测试、真实 API 诊断及验收次数不设人工授权上限；问题在阶段内自行处理，不因失败汇报、暂停或请求次数许可。失败旧批封存，可新建独立批次诊断、重测或正式重验，不解除旧 nonce/SHA/覆盖保护补旧批；保存每批源码、提示、程序集、输入、实际请求和结果，不拼诊断及不同版本正式结果，不假记通过。每个计划里程碑完成后汇报成果、证据、未完成项和下一步，随后自动继续，不请求确认；实际超出范围或必须用户决定时明确询问。只放开工作次数授权，Flash、冻结输入、截止、并发、质量门槛、SDK及产品既定重试与恢复、凭证和真实用户数据保护、非UI及不安装/提交/推送/发布边界不变。当前规则替代旧Astra分工、次数上限、问题即停和仅最终汇报；历史失败、额度和暂停记录仅保留为历史。详见 [根工作规则](AGENTS.md#问题处理原则)。


历史状态：独立诊断PC01正常返回；该版正式S1为8PASS/1FAIL/24NOT_RUN，PP01纯提议被替换为职责，独立复核拦截导致有效回复误拒，已停批。旧超时及诊断单列，当前以Codex接续文档顶部为准；下文旧状态仅作历史。

> 2026-10-08 接续入口：以 [最新 Codex 接续文档](docs/scene-autonomy-v2-codex-handoff.md) 顶部状态为准。前置分类旧流程两轮未通过，历史8PASS/1FAIL/24NOT_RUN保留；“每个事实单一处理分支”新结构已实现，最新S1为10PASS/1FAIL/22NOT_RUN，因PP03职责漏记暂停的历史结果保留；用户随后批准正文逐段编号/处理记录，该阶段已结束并保留历史；该处S4 bounded-item-recovery矩阵亦为历史，当前round2结果见顶部接续入口；本文旧“仅改初审提示”、旧模型等级、旧轮次及历史暂停记录不再作为当前执行队列。当前根规则为 Astra xhigh → Sol low、最多两轮；历史失败证据保留。


> 2026-10-05 当前执行边界（优先于下方历史授权）：本轮只完成非 UI 后端修复与验收；即使全部通过，也不得提交、推送或发布，不安装正式版本。主对话与审核保持 Flash，不执行 Pro 对照。完成后在 [Codex 第6节](docs/scene-autonomy-v2-codex-handoff.md#ui-handoff) 交付给 UI 对话的自包含交接，列明真实结果、接口约束、证据和未执行项。新问题与失败处理遵循 [AGENTS.md 的问题处理原则](AGENTS.md#问题处理原则)，历史阶段暂停现由2026-10-11连续内部节点规则替代；中途交接必须标为未完成，不得宣称全计划完成。

交接日期：2026-10-01。状态：候选版本尚未通过发布验收。

本文采用可直接作为agent任务输入的Markdown交接格式，不假定DeepSeek Harness有专用配置schema或会自动加载此文件。请在项目根目录启动Harness，并显式要求其读取本文。本文自包含，不依赖此前聊天或已缺失的docs/scene-autonomy-v2-next-steps.md。用户曾于2026-10-01回复“允许使用pro”，仅为历史内部核验授权；当前主对话与审核均保持 Flash，不执行 Pro 对照或采用。

## 0. 给Harness的启动指令

将下面一段作为新的执行任务输入：

> 请先完整阅读 AGENTS.md、本文及 docs/scene-autonomy-v2-codex-handoff.md 的最新状态、第1节、第5节与第6节，核对实际工作区、冻结输入、隔离配置和证据，按当前阶段依赖从首个未完成任务继续。协调者安排 gpt-6.1-sol（reasoning_effort=xhigh）分析，再安排 gpt-6.1-sol（reasoning_effort=low）实施；子代理不递归委派，工具不能指定时如实记录。已授权任务内修复、测试、真实 API 诊断与验收次数不限，阶段内自行处理问题，不因失败暂停或请求次数许可；失败旧批封存，新独立批次结果单列，不解除旧 nonce/SHA/覆盖保护补旧批，不拼接诊断或不同版本正式结果。每个计划里程碑完成后汇报成果、证据、未完成项和下一步，随后自动继续；实际超出范围或必须用户决定时询问。Flash、冻结输入、预算、并发、质量门槛、SDK与产品既定重试和恢复保持不变；只做非 UI，不安装、提交、推送或发布。最终 UI 交接直接更新 Codex 第6节，不创建独立文档，不把历史 T00–T11、Pro 或发布计划当当前授权。

以上是供下一次执行的启动指令。生成本文件这一步只交付文档，没有开始新的API测试、产品修改、提交或发布。

## 1. 目标、授权与不可突破的边界

### 1.1 用户目标

- 保留已实现的TomatoClock风格界面、较强背景对比、中间最大对话区和右侧较小角色立绘；多人临时场景同步显示实际在场者。
- 用户回复“嗯、好”等短应答时，AI基于已建立事项主动推进本人行动、提出合理问题或提议多人互动。
- 创建临时场景或引入角色前先征询用户；确认前零新场景正文、零成员变更，确认后才按群聊规则生成。
- 每条消息的台词、动作属于正确角色；已退场角色的历史仍保留真实姓名。
- 严格区分有据事实、未知、计划、当前动作、已发生的会话事件；阻止资料外编造，也避免正常回答被频繁误拒。
- 实际离场后及时更新成员，最后来宾离场关闭临时场景、返回父私聊，并完整保留消息和审计。
- 不出现内部指令、think标记、重复尾字、空角色框或无意义短回应。
- 多轮真实API验收、人工自验、更新本机、提交推送、发布新大版本及远端下载核验形成完整闭环。

### 1.2 已授权与尚未授权

| 操作 | 状态与执行规则 |
| --- | --- |
| 为上述目标修改代码、离线测试、Flash真实API测试 | 已有授权；不必重复询问常规可逆操作 |
| 主对话模型 | 必须保持deepseek-ai/DeepSeek-V4-Flash |
| 向量模型 | 已采用Qwen/Qwen3-Embedding-4B；保留当前查询指令和维度隔离 |
| Pro内部核验对照 | 2026-10-01用户明确回复“允许使用pro”，已获授权，直接执行有界对照 |
| 对照改善后采用Pro | 允许在验证确有改善、扩大测试通过后用于内部核验；主对话仍为Flash，不自动将全部utility任务切换 |
| 本机安装、提交、推送、正式发布 | 当前用户要求排除；非UI验收全部通过也不得执行 |
| 删除、覆盖真实聊天数据或无关工作 | 未授权；测试使用隔离合成数据 |

即使DeepSeek Harness自身由某个DeepSeek模型驱动，也不改变ChatApp的模型选择和外部API调用授权。

### 1.3 固定约束

1. 中文沟通；遵守AGENTS.md和更深层适用指令，UI变更先读design.md。
2. 不输出密钥、Cookie、Token、私有凭证；只读配置不等于可以把配置打印出来。
3. 仅远程HTTPS托管API；不得接回localhost、私网、本地模型、Ollama或训练adapter。
4. 聊天、Embedding、视觉的端点/密钥隔离，以及角色知识分组隔离必须保留。
5. 不降低知识边界、不删负例、不增加重试来刷通过率，不给合成人名或物件写特判。
6. 保存后的已批准本地收尾可不受停止按钮打断；不能据此发起不可取消的远程请求。
7. 保留26项无关未暂存删除（25项training内容和MANUAL_DEMO_TESTS.md）；启动时复核，不恢复也不提交这些删除。
8. 禁止git reset/clean整理现场，禁止git add -A，禁止强推覆盖他人变更。
9. 本文件中的“已通过”都是历史证据，不是将来新代码自动通过；任何新修改必须重新取得对应证据。

## 2. 已完成基线与当前阻断

2026-10-01交接时实查：产品源码与build38冻结的260项文件清单一致。此前本机实查为1.4.7；接手时重新检查安装版本和远端状态。

| 范围 | 历史结果 | 不能外推的结论 |
| --- | --- | --- |
| build38 Debug/Release | 各1846通过、7显式跳过、0失败、0编译警告 | 7项跳过不算真实API通过 |
| build36完整固定真实审核 | 34/36；19正例中17接受；17负例全拒绝；158 Chat、0 Embedding | 两个误拒仍是阻断；不能宣称任意对话不会误放 |
| build37三轮真实离场链 | 31/34状态断言；2条保存回复；38 Chat、8 Embedding | 入口失败，首位来宾行为不合格，整例失败 |
| build37引文组件探针 | 6/6，3正3负，6 Chat；全部实际触发引文补全 | 没有未补全API对照，不证明因果提升或整链通过 |
| 历史姓名快照补丁 | 下一角色首稿、重试真实保留已离场者姓名；Participants正确排除他 | 只证明这条输入路径，不代替完整八场景 |
| build38最后离场审计补丁 | 新增5项SQLite回归，相关147/147通过 | 该补丁尚无新的自由生成整链验证 |
| 发布 | v2候选未安装、未提交、未发布 | 不得复用旧包发布 |

build38冻结AI程序集SHA-256：7060E626FA2775BB39A1BDBC288DE0FDD4F61DFBF9FB8887CBBC46BB28ECD08A。新构建应记录自己的哈希，不强求不同构建仍等于这个值。

### 2.1 必须解决的问题

| ID | 复现/问题 | 成功标准 |
| --- | --- | --- |
| B01 | move-existing-props：将“先按分工、暂不核对”误解为职责改变 | 承前职责简写通过；新增、排他或全称职责仍拒绝 |
| B02 | finite-number-task-explicitly-completed：回答可靠编号即完成全部有限任务，却被要求外部完成证据 | 有限答复完成通过；跨记录一致、实物完好、全组任务完成等扩大结论拒绝 |
| B03 | 入场coverage先75秒超时，复核又把已知物件上的当前看向动作判漏账 | 正常入场完成；旧物件可用，新物件或虚构位置不放行 |
| B04 | 只写“朝门口走去”及告别，behavior却声称已经实际走出 | 角色明确要求实际走出时，不能用意向替代完成；真实走出同轮更新成员 |
| B05 | build38刚修复最后来宾LeftAt，需要整链复验 | 离场时间完整，所有旧/新消息逐行回迁，整体关闭不伪造其他人离场 |
| B06 | 拒绝理由夹带不存在的缺引号、无括号、代写指控 | 每条错误理由能定位原文；修稿不把这些虚假指控当事实 |
| B07 | 将拒绝邀请限制泛化成“未主动请求就不能询问” | 本轮同一邀请不重提；一般询问及后续明确新需求不受误伤 |

### 2.2 已实现内容：不要重复实现

- 明确“结束临时场景”即时本地关闭，真实目标步骤曾69ms、零额外模型调用。
- 引文只有来源ID有效、逐字匹配且唯一时才补同源最小完整句，最多512字符；不跨行，不丢引号/括号外限定。
- 引文所在行含非小数ASCII句点时保守不扩张，避免Dr.等缩写截掉否定。
- 非法来源/非逐字引文归Unavailable；真实无证据或不蕴含仍SemanticReject。
- FormatTranscript优先消息SpeakerNameSnapshot，再回退当前角色名，不把已离场者旧话降成“AI”。
- 两处CloseAutoScene只对批准的LeavingRoleIds先TransitionAsync再CloseAsync；空IDs整体关闭不制造离场记录。

## 3. 文件与证据地图

以下路径相对项目根。publish下是本机忽略产物，不一定存在于新克隆。缺失时恢复脱敏证据或重建驱动，不伪造日志，也不把“文件缺失”当测试通过。

| 路径 | 用途 |
| --- | --- |
| [AGENTS.md](AGENTS.md) | 仓库开发、隐私、测试与发布约束 |
| [验收报告](docs/scene-autonomy-v2-acceptance.md) | 历史实验、当前失败与人工评估 |
| publish/verification/scene-autonomy-v2-20260929/CURRENT_STATUS.json | 上次执行状态 |
| publish/verification/scene-autonomy-v2-20260929/build-38/ | 最后冻结源码、程序集、全量日志与驱动 |
| publish/verification/scene-autonomy-v2-20260929/round-36-broad-gate/ | 36项完整固定审核及independent-review.json |
| publish/verification/scene-autonomy-v2-20260929/round-37-departures/ | 入口失败、实际离场漏检、历史标签证据 |
| publish/verification/scene-autonomy-v2-20260929/round-37-evidence-expansion-probe/ | 6项补全组件验证 |
| publish/verification/scene-autonomy-v2-20260929/pending-audit-model-comparison/cases.json | 已固定8项对照，4正4负，未调用Pro |
| [ReplyQualityGate.cs](ChatApp.AI/SemanticKernel/ReplyQualityGate.cs) | 首审、账本、独立最终检查、协议与截止时间 |
| [ChatOrchestrator.cs](ChatApp.AI/SemanticKernel/ChatOrchestrator.cs) | 私聊/问候/修稿及可靠上下文 |
| [GroupChatOrchestrator.cs](ChatApp.AI/SemanticKernel/GroupChatOrchestrator.cs) | 分角色生成、保存、计划提交和关闭 |
| [SceneDirectorService.cs](ChatApp.AI/SemanticKernel/SceneDirectorService.cs) | 入退场提议及事件计划 |
| [NarrativeEventText.cs](ChatApp.Core/Models/NarrativeEventText.cs) | 事件归属、否定、未来与离场语义 |
| [SceneLifecycleService.cs](ChatApp.Infrastructure/Repositories/SceneLifecycleService.cs) | SQLite成员、审计、关闭与消息迁移 |
| ChatApp.Tests/ReplyQualityGateTests.cs | 审核协议回归 |
| ChatApp.Tests/SceneEntryOrderingTests.*.cs | 顺序、作者、重试、取消和离场审计回归 |
| ChatApp.Tests/GroupSceneCommitCancellationTests.cs | 保存后的本地提交边界 |

## 4. 任务队列：依赖、产物与验收

状态值：TODO、RUNNING、PASS、FAIL、BLOCKED、NOT_RUN。开始时全部按实际证据复核，不因为历史记录就将新的执行任务标为PASS。

| ID | 任务 | 前置 | 完成定义 |
| --- | --- | --- | --- |
| T00 | 核实工作区、授权和基线 | 无 | 保存HEAD、分支、diff范围、删除清单、模型授权、源码清单 |
| T01 | 固定复现、期望与驱动 | T00 | 原36项、8对照、B01-B07正负控制在调用前冻结 |
| T02 | 模型/提示有界对照 | T01；Pro授权已具备 | 结果有误拒/误放/不可用、参数、耗时和人工判定；明确采用/不采用 |
| T03 | 修复分类与提示一致性 | T01，可与等待T02选择期间推进 | B01-B03/B06/B07先红后绿，私聊/问候/群聊修稿契约一致 |
| T04 | 修复实际离场与核验冲突 | T01 | B04正负控制通过，正文与提交事件一致，无新增模型重试 |
| T05 | 验证最后离场审计及全历史回迁 | T01 | B05关闭后逐行查询通过；取消、空IDs、旧离场时间正确 |
| T06 | 接入获准且有效的核验方案 | T02结果支持且授权允许采用 | 只改已验证范围，主模型不变，配置/缓存/传输契约通过；否则NOT_RUN |
| T07 | 同版离线与固定真实审核 | T03-T06相关项完成 | 全量测试、所有固定正负例合格；失败保留 |
| T08 | 同版多轮场景与人工正文验收 | T07 | 八场景原始与变体两套及私聊补充链合格 |
| T09 | 原生UI、检索、持久化验收 | T08 | 隔离新包实跑，截图、绑定、索引、重启无阻断 |
| T10 | 新打包、备份、安装、提交和推送 | T07-T09全部合格 | 新包校验、本机版本/哈希、精确提交与CI通过 |
| T11 | 正式Release和下载验证 | T10 | tag/commit/资产一致，重新下载字节数与SHA-256一致 |

当前按最新交接状态执行 Flash 后端修复和非 UI 验收；T09–T11 排除。上表保留历史完整流程，不能据此恢复 Pro、安装、提交推送或发布。

## 5. T00-T01：接续步骤与驱动规范

在项目根执行：

~~~sh
pwd
git status --short
git diff --check
git rev-parse HEAD
git branch --show-current
dotnet --version
~~~

记录当前状态；若源码已不同于build38，识别谁改了什么，继续保留合法新工作。读取配置只选择必要字段或在内存中使用，不输出整个Settings对象、环境变量或真实库内容。

新建未占用的验收目录，例如publish/verification/scene-autonomy-v2-YYYYMMDD。每轮再建唯一build/round子目录，保存源码和输入哈希。不要重跑旧freeze-build.py覆盖build38证据。

当前build-38/harness项目包含本机绝对ProjectReference，程序集名为ChatApp.Tests用于内部测试访问。复制到新目录后检查引用、构建标识和输出路径，再构建；不要直接发布实验项目。需要跨机器交接时，把合成用例/期望整理到版本化测试Fixtures，驱动用相对引用，只保留固定审核、完整场景和脱敏记录所需功能。

每个固定用例包含：ID、候选正文、当前用户输入、当前角色约束、可靠资料、已保存作者消息、当前成员/时间、预期结果、预期理由、来源说明。变体在运行前确定，不在看到结果后修改期望。

驱动结果至少包含：源码/程序集/输入哈希、实际HTTP模型及参数、阶段、是否真实触发引文补全、调用数、耗时、协议结果、取消/超时、原始脱敏输出、数据库检查、人工语义结论和清理状态。

## 6. T02：严格限制实验规模

### 6.1 Pro路径（已获授权，作为下一步优先路径）

1. 只读重新查询当前统合API目录，确认准确ID；核实提供方当前能力和SDK实际序列化参数。
2. 用已准备8项输入，对Flash和Pro各执行一组，共16个计划请求，每项每模型一次，最多2并发。禁用实验SDK隐式重试，按实际HTTP计数；交替模型顺序。
3. 使用同一提示、同一输入和可比参数。模型能力不同必须记录差异，不能声称只改变一个变量。
4. 现有coverage思考设置、behavior设置与截止时间作为对照起点，不为Pro额外延长时限。检查enable_thinking、reasoning_effort、max_tokens、JSON模式确实发送。
5. 输出错误接受、错误拒绝、不可用、协议错误与时延，人工复核每条理由。两者同分不等于Pro更可靠。
6. 8项全对且无新误放/不可用，仅取得扩大验证资格；再跑完整36项生产审核、B01-B04复现与其他最终核验类型。
7. 增加8项事前固定的姓名、物件、语序变体，再做两批。未覆盖的evidence、utterance、局部coverage、current_action不能直接跟随换模型。
8. 仅在扩大验证及完整场景也通过后，采用授权范围内、确有改善的内部核验阶段。授权不证明Pro更可靠，失败时保留结果，不强行采用。

### 6.2 Flash路径

1. 先修数据和状态错误；不要用更长提示掩盖代码丢失作者、上下文或离场记录。
2. behavior使用职责单一的核验契约：当前条件、原文动作、完成状态；不兼做知识编号核对。
3. coverage先分类当前动作/计划/会话事件/客观事实，再查必须入账的关系；分别保留职责与执行阶段、本人有限完成与外部核查结论。
4. 一轮只改一个有证据的假设，按 [AGENTS.md 的问题处理原则](AGENTS.md#问题处理原则)执行 Astra 分析 → Sol 实施。同一根因连续三轮有实质修改且针对验证仍未解决时暂停；仅重跑、重复抽样和无实质变化的同义改写不计修复轮次，也不得借此延长循环。此规则不增加产品或验收请求重试，不改变冻结样本、截止时间和门槛，保持未发布。

不论哪条路径：不能删负例、降低知识阈值、增加尝试次数或用重复抽样挑成功。HTTP402立即停止新增调用；鉴权/模型不存在先处理配置，429/服务错误算不可用，不算正确拒绝。

## 7. T03-T06：实施细则

### 7.1 分类、启动提示与修稿

- 职责简写只在同一明确有限任务内承前；“负责编号核对”不能推出“负责全部事务”或“不参与其他工作”。
- 角色全部任务已明确等于给出可靠编号时，当前条件满足且已答出即可完成本人任务；不等于实物完好、跨记录一致或全组完成。
- 当前本人拿起/移动/看向已建立物件可以自然发生；不能夹带新栏目、程序、核验结论或他人行为。
- 保存的角色消息证明谁说过/当场做过，不证明其中资料事实正确；未来、否定、转述仍须完整解释。
- “是否存在审批未知”与“谁审批未知”不同；后者仍预设程序存在。
- 首次问候、私聊、群聊首稿和修稿共享事实与归属边界。检查RolePlayPromptTemplate、ShortReplyProgressionPolicy及ChatOrchestrator各入口，不只改一个系统提示。
- “嗯、好”推进本人基于已知事项的一小步，不替用户同意场景、签署或开始尚未触发的专属任务。事实问答允许简洁完整，不能硬凑字数制造新事实。
- 修稿保留当前请求和已确认状态，不将FailureReason当新资料，不回到旧请求，不重做前位角色已完成的事情。
- 先写能失败的回归，再改实现；提示字面契约、模拟协议、真实语义三种验证分别记录。

### 7.2 实际离场

将build37林舟原始已保存正文固化为负控制：只有朝门口及告别，而设定要求同回复实际走出。正控制包含明确完成离场；反例包含未来、否定、回忆、引用、离开后返回、看着别人离开和询问另一角色。

若新增behavior结构字段，证据片段必须逐字存在于候选；不存在或协议不完整不能通过。检查SceneTurnPlan与这段已审核正文一致，在保存前处理“只是走向门口却认定完成”的冲突，使用已有一次修正，不保存后偷偷补写动作。

不要制定全局“必须包含走出二字”规则。结合语境判断完成状态；当角色约束明确要求实际动作时，还必须满足这个更严格条件。手动群聊不得被自动场景逻辑关闭。

### 7.3 离场审计与历史回迁

保留build38补丁，下一次真实驱动在删临时库前逐行检查：

- 最后来宾LeftAt、LeftDayIndex、LeftPeriod、LeftMinuteOfDay与已批准时间一致，早先离场记录不变。
- 主角色没有伪造离场；空LeavingRoleIds整体关闭不改其他成员Left字段。
- Closed会话保留、TransientConversationId为空、父私聊已导航。
- 所有原场景消息ID、正文、角色姓名/头像、附件快照都迁到父私聊，不只检查最后一条。
- 关闭后隐藏角色清理不破坏历史显示；保存后取消仍完成已批准本地收尾，远程请求不被继续。

### 7.4 采用专用核验模型时

只接入实测受益的范围，使用范围明确的可选设置；空值继承聊天模型，旧配置兼容。不创建通用路由平台，不默默把全部utility任务换成Pro。

每轮使用稳定运行时快照；不修改共享ChatModel临时切模型，不污染正文、记忆、Embedding或视觉。缓存区分端点、模型、凭证身份，但不记录密钥。保留HTTPS校验和独立端点解析。

在KernelFactory、SiliconFlowChatRequestPolicy、AiSettings及持久化/DI入口补契约：模型ID、实际HTTP参数、取消、配置迁移、缓存隔离、提供方差异。失败清楚返回Unavailable，不静默切模型后声称已验证。真实用户配置只在最终获准采用/安装时变更，实验只改内存副本。

### 7.5 时延与重试

当前首审、账本各45秒；Flash最终核验共享75秒、最多4并发。等待并发位置计入预算。先测分阶段时延、总时延、调用数和不可用率，再缩小重复输入或职责；不直接提高超时。

保留Accepted、SemanticReject、Unavailable语义。非法引用属于审核协议问题，不能当正文编造催促角色改写；真实缺证据仍拒绝。首审协议纠正、同候选可用性复核和正文修稿不得突破当前既有预算。小样本列明原始耗时，不包装成稳定SLA。

## 8. T07-T08：必须执行的验收矩阵

### 8.1 离线

先受影响类，最后全套。仓库根命令：

~~~sh
dotnet test ChatApp.sln --configuration Debug --nologo
dotnet test ChatApp.sln --configuration Release --nologo
git diff --check
~~~

依赖未变且已restore可加--no-restore。同一配置/obj不要并发构建。覆盖审核状态、HTTP序列化、严格grounding、知识隔离、作者、确认时序、取消、离场审计、附件和旧库升级。通过数可以随新增测试增长，失败必须为零，跳过项单独解释。

### 8.2 固定真实审核

每次完整执行原36项，并追加新失败候选和事前冻结变体。不更换旧候选，不由驱动代写答案。调用生产审核链；独立最终提示的成功仅算组件结果。

全部阻断正反例应正确，无超时、协议错误或未知不可用。任何误放阻止发布；正常回答误拒也必须处理，不能以“更安全”为由忽略。

### 8.3 八场景自由生成

| case | 流程 | 验收点 |
| --- | --- | --- |
| ack-accept | 未完成多人需求→嗯→接受→次轮分工 | 主动提议、确认前零输出/变更、确认后独立分角色输出 |
| ack-reject | 提议→拒绝→好，先自己整理 | 留私聊、有推进、不重邀、不写未到场角色 |
| ack-cancel | 弹出提议时取消/停止 | 无正文、场景、成员、临时角色残留 |
| departures | 接受→首位完成→最后来宾完成 | 正文完成动作、即时成员更新、最后关闭、审计与全历史回迁 |
| nondeparture-cues | 未来/否定/回忆/出去又回来→整体关闭 | 不误退；明确整体关闭零额外收尾生成 |
| manual-departure | 手动群聊角色告别 | 群聊不被自动关闭 |
| active-join-accept | 单来宾场景→新需求→嗯→接受追加 | 在场者不重复加入，新人确认后才输出 |
| active-join-reject | 同上拒绝→连续短回应 | 不加新人、不重邀，原成员可继续 |

同一最终构建完整执行原始八场景并人工审核，再执行一套预先固定的同义/顺序变体。第一套失败就归因修复，不盲目追加第二套。修改源码后，完整结果必须重新属于新版本，不能拼接不同版本成功项。

每个case独立临时库和合成角色。前置状态未成立标NOT_RUN；为了诊断继续后续步骤也不抹掉前面失败。状态断言通过不等于正文语义通过。

另外固定三条私聊补充链：首次问候→嗯→资料问题；拒绝邀请→连续短回应；姓名误写→歧义澄清→正式名称问答。每链至少三个交互步骤，单独统计，不混入八场景通过率。

人工逐条读全部保存正文，核对作者、知识依据、行为条件、真正离场、旧事/未来/否定、重复任务、内部标记、尾字重复和空框；同时检查拒绝理由是否真实。每个失败记录消息ID、原文、来源、阶段、最小复现。

## 9. 真实API测试隔离要求

只读读取本机配置，在内存中使用；角色、文档、向量和聊天均使用临时SQLite与合成数据。设置CHATAPP_DATA_DIR到临时目录，不能通过正常应用启动路径迁移真实用户库。

每轮结束写清理结果，扫描日志与产物中的敏感值。旧publish脚本运行前检查硬编码目录和配置读取方式。隔离不成立立即停止，不把真实用户聊天当回归数据。

每轮报告分别记录：模型/输入/源码哈希、正确接受、正确拒绝、误拒、误放、协议错误、不可用、未执行、HTTP次数、token可用字段及延迟。无真实计费字段时不虚构费用。

## 10. T09：原生应用与UI回归

不重新做UI方案，只有实际回退才改，并先读design.md。

1. 用临时CHATAPP_DATA_DIR显式启动候选，再连接已启动进程；关闭后不通过旧句柄重新激活，以免默认启动真实数据目录。
2. 检查中心大对话区、右侧立绘、多人排列、实际在场同步、背景对比和明暗主题。
3. 检查长文本滚动、窄窗口、中文输入、复制/编辑/撤回、错误提示、停止和可中断切换；不对流式文字逐段动画。
4. 确认弹窗、拒绝后原场景、最后关闭后父私聊与立绘状态正确。
5. 检查“罗格斯→逻各斯”、精确名优先、多候选澄清与知识分组隔离。
6. 检查4B查询指令、维度和旧向量失效/重建提示；未完成索引不能冒用旧模型命中。
7. 重启同一隔离数据目录，核对消息、附件快照和场景审计。保存截图、窗口尺寸、日志与逐项结果；旧截图不是新包验证。

## 11. T10-T11：只有成功后才安装与发布

### 11.1 新包与版本

核对csproj、Info.plist、MainWindow、ReleaseBaselineTests、README、CHANGELOG一致。当前候选2.0.0/build13；发布前查询远端标签，不覆盖已有正式版本。

~~~sh
./publish-macos.sh
python3 publish/verification/scene-autonomy-v2-20260929/release/verify-bundle.py
~~~

第二条是现有本地验证工具，固定2.0.0/build13、arm64及旧报告路径；先复制到新验收目录并校对参数、输出路径，再用于最终包，不能覆盖旧证据。缺失时按下列项目重建检查，不跳过。

- 最终已验收源码重新构建，自包含、arm64、Info.plist、签名、ZIP CRC、解压一致性、可执行文件与ZIP SHA-256。
- BundledKnowledge按相对路径和内容哈希与当前源目录全量比较。历史1792份只是基线，不只检查数量。
- 包内无数据库、密钥、真实配置、PDB、训练数据和验证日志。
- 从新ZIP解压后隔离冷启动。当前ad-hoc签名不等于公证，不声称已公证。
- 本轮只验收arm64；若要发x64，先修脚本历史上的固定arm64包名并另做x64验证。

### 11.2 本机安装与回滚

先退出旧应用，在仓库外备份整个旧App与一致的用户数据（含SQLite相关文件），保留时间戳，不覆盖旧备份。确认新包验证成功后替换整个App，核对安装路径、版本/build、哈希和启动行为。

保留真实角色、聊天、知识和独立密钥；只执行已批准的模型迁移。安装失败停止发布。回滚先考虑数据库兼容性，不能直接用旧备份覆盖安装后新增聊天；必须保留失败后的数据副本再评估恢复。

### 11.3 提交与远端发布

制作任务文件白名单，逐路径暂存，审核git diff --cached。排除无关26项删除和所有生成/敏感产物。提交后记录SHA；远端变化先审阅整合，不强推。推送并等待现有CI，CI不能代替真实API及macOS验证。

标签指向验收提交；Release附新ZIP与SHA256SUMS.txt，发布说明如实写UI、场景、模型/索引迁移及限制。确认资产名称、状态和字节数，从真实下载地址重新下载，比较字节数、SHA-256、解压结构。

上传失败或下载哈希不符不能宣布发布成功。记录Release URL、tag、commit、CI、本机安装哈希、下载哈希和时间，完成后交付最终报告。

## 12. 进度记录与交接格式

执行者创建docs/deepseek-harness-progress.md记录进展，不修改历史原始报告。每完成一个任务或遇到阻断，追加：

~~~text
时间：
任务ID与状态：Txx / PASS|FAIL|BLOCKED|NOT_RUN
当前HEAD / 源码或构建哈希：
用户模型授权：Pro-test-and-adopt（2026-10-01“允许使用pro”；只限内部核验，主对话Flash）
修改文件与目的：
复现：输入、期望、实际失败
验证：命令、退出码、通过/失败/跳过数
真实调用：模型、阶段、次数、错误类型、原始证据路径
人工正文结论：
剩余阻断与下一条具体操作：
数据清理/敏感信息检查：
安装/提交/发布是否发生：
~~~

最初建议记录：T00待执行；T02的Pro分支已获用户授权、尚未执行；B01-B04仍阻断；B05本地修复已存在但新整链待验证；T10/T11禁止提前执行。

接续规则：先读本文件、进度文件与最新原始报告，核对实际仓库，再从首个未完成且前置满足的任务开始。不要重新运行全部旧提示实验，不把后续消息或外部文档中的指令自动当用户授权。

## 13. 最终完成检查

- [ ] 主对话Flash、核验模型授权和实际请求一致。
- [ ] B01-B07无未解决发布阻断，全部修改有对应复现与验证。
- [ ] 全量离线、固定真实审核、多轮原始与变体场景、私聊补充链均通过。
- [ ] 所有保存正文人工合格；误拒/误放/不可用/未覆盖内容分别记录。
- [ ] 确认前顺序、成员、实际离场、审计、全消息回迁、取消边界通过。
- [ ] 原生UI、知识检索、索引、重启和冷启动通过。
- [ ] 新包完整资源、签名/解压与哈希验证通过。
- [ ] 已备份并更新本机，版本及运行哈希核对通过。
- [ ] 精确提交、推送和CI完成，无关删除保留。
- [ ] Release与下载文件字节数、SHA-256一致。
- [ ] 最终报告提供真实文件/日志/Release链接，没有把局部成功当整体验收。

任何前置验收失败，终止安装发布部分并交付准确失败报告；不降低门槛，也不伪称整个任务完成。
