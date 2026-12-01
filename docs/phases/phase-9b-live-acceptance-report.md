# Phase 9B Result

## 2026-12-01 桌面审批与冷启动

冻结提交 `4e6d4bd`（`4e6d4bdbcd1beb2fb832636780e34851bada74d5`）的 macOS ARM64 打包桌面 H/J 定向实机运行 `8313c2d2-7553-4e48-a73f-30598c4a0e70` 中，**H（`approve-once`）与 J（`cold-start`）全部 `PASS`**（定向证据包整体按范围记为 `LIVE_PARTIAL / STOPPED`，已通过 `phase9b:validate-live-evidence` 校验，SHA-256 `510e1f6b8362937d5431e92f02fcafd5a7856dd658e05fc653630385662a0f1d`）。

| 验收项 | 实机结果（Run `8313c2d2-7553-4e48-a73f-30598c4a0e70`） |
| --- | --- |
| H — 一次性审批与跨任务隔离（`approve-once`） | `PASS`（49.405s）。打包 Device Node 通过原生写隔离校验；首条 `/task` 经桌面一次性批准后写入 37 字节文件，落盘内容、持久化产物清单和桌面显示的 SHA-256 一致（`0409bee45c3d50d9d478753e59b29a4115e4dd40b59475b91728aef0a5440cdd`），且原审批决定重放通过（Task `01A2314D-3586-750B-A1D7-4657B98364E1`、Execution `01A2314D-35E2-7E18-BB66-ACE1B11ADA13`、Approval `01A2314D-649D-7F00-8519-75D3C8339D7F`）。第二条 `/task` 进入单文件写权限待审批后，重放首条审批返回 `HTTP 200` 且在 3 秒内 16 次独立快照与目录观测中未影响第二条任务、审批或文件；随后桌面拒绝第二条任务（`approval_denied`，无第二文件写入）。 |
| J — 冷启动恢复与连续性（`cold-start`） | `PASS`（11.556s，Conversation `01a2314c-f4a1-7607-a2d7-1a6c0a5410c9`）。桌面正常退出关闭首个 Realtime 会话，重启 API 与桌面后完整恢复原会话、2 条终态任务、4 条通知、2 条审批（`Approved/Once` 与 `Denied/Once`）及 1 份产物（`artifactRestoreStatus=complete`，SHA-256 一致）；续发普通消息在同一会话推进序列 `10 -> 12` 且未改动既有任务、审批或产物；二次正常退出后 2 个 Realtime 会话均关闭。 |

本轮预算、绑定与清理全部通过：使用 4/4 provider 请求、2/2 Realtime 连接、2/2 委派、2/2 Codex 任务、0/0 重试；包与控制器 1,346 项绑定校验通过，桌面正常退出且运行目录与 launchd 任务已清理。结合 `454f508` 已通过的 A–G 与 I（Run `32a7e858-c1e1-45f3-8132-86eb070605e6`），PR #9 的 A–J 十项桌面实机场景均已获得打包实机通过证据（单次定向 H/J 证据保持 `LIVE_PARTIAL` 标记，不冒充单次合跑 A–J 全量包）。

本轮前置诊断与历史尝试记录：

- 冻结提交 `5570964`（Electron `44.9.1`，重打包并通过 Keychain 持久化/重启冒烟、原生写隔离与 1,346 项绑定）的定向 H/J 运行 `0c7024b5-5757-4972-a749-48a12ecf1329` 验证了 `/task` 对两条任务的连续委派和首条 37 字节审批写入（SHA-256 `307b2aa388ce6ff1d809ebce7b75134ae671c117a2e48d95f349f056b6c31317`），但在跨任务重放快照检查处以 `VALIDATION_FAILED` 停止（2 provider 请求、1 Realtime 连接、2 委派、2 Codex 任务、0 重试；退出、绑定与清理通过）。根因是 `runApprovalScenario` 在等待桌面渲染待审批和完成 `approval.requested` 通知的 `markDelivered` 回执（`Pending -> Delivered`）之前就触发 `onPending` 拍摄快照。
- 提交 `4e6d4bd` 修复了 `runApprovalScenario` 与冷启动前快照的等待顺序并补充回归测试，Phase 9B 离线合同通过 `254/254`，`eslint .` 通过；复用未变动的 `5570964` 打包产物重新生成 1,346 项绑定并完成独立隔离 Codex `0.154.0` 登录。
- `4e6d4bd` 首次定向尝试 `4d53c4c2-76e6-4a2d-bb45-bfee5d6de404` 在进入 H/J 前因启动自动连接按钮竞态停止于 `connect`（1 provider 请求、0 Realtime 连接；清理与绑定通过）；复用同一保留登录后的重跑 `8313c2d2-7553-4e48-a73f-30598c4a0e70` 完整通过 H 与 J。
- 更早冻结提交 `02b2c8d` 的 H/J 定向实机运行 `afb2f1a6-d922-455c-9d8d-d600ac72a0c7` 结果为 `LIVE_PARTIAL`。H 的第一个任务经桌面一次性批准后写入 37 字节，落盘文件、持久化产物清单和桌面显示的 SHA-256 一致，同一审批决定重放成功。第二条委派消息已持久化，180 秒内仍只有第一个任务，跨任务审批隔离检查超时。H 记为 `FAIL`，J 记为 `UNVERIFIED`。本轮使用 2 次 provider 请求、1 个 Realtime 连接、1 次委派、1 个 Codex 任务，重试为 0。桌面正常退出，运行目录清理通过。随后 `e5485c3` 新增了 `/task 任务内容` 显式委派命令。

## 2026-11-30 交付状态

PR #8 已于 9 月 28 日合入 `main`，合并提交为 `61ec3ef`。Codex 0.154.0、任务续跑和桌面验收改动通过同一分支的新草稿 PR 交付。[PR #8](https://github.com/HoboCY/Jarvis/pull/8)

11 月 30 日，macOS ARM64 打包桌面的 `--run-targeted-gaps` 通过。本次运行使用 Codex 0.154.0、真实 Realtime 和 Device Node。验收源码对应 `b091187`，本地记录为 `product-targeted-gap-recheck-zmvlmgg6.json`，结果为 `PASS`，整阶段证据为 `LIVE_PARTIAL`。[PR #9](https://github.com/HoboCY/Jarvis/pull/9)

| 验收项 | 实机结果 |
| --- | --- |
| 委派与答复 | Realtime 公布委派工具，SDK 调用 1 次，桌面 IPC 成功 1 次。Device Node 重启 1 次。同一任务、执行和线程只形成一次答复续跑。 |
| 授权读取 | 答复后按附件序号读取匹配 SHA-256 的文本。设备留下 1 条对应续跑的读取记录。结果含文件内的随机值与 `alpha`，文件内容未变。 |
| SignalR 与冷启动 | 断线期间任务完成。重连后显示 0 个活动任务、1 个成功任务和 1 条未读完成通知。Realtime 自动轮换，桌面正常退出，API 和桌面重启后在同一会话继续发送消息。全程 1 个会话、1 个任务、1 次执行、3 个 Realtime 连接，退出后无遗留连接，运行目录已清理。 |

旧包曾稳定记录 4 条已持久化的消息和 0 次委派 IPC，最后一条为助手完成的文本，未创建任务或输入请求。旧记录缺少 SDK 工具调用数据，无法进一步确定当时模型的具体选择。新提示明确由桌面立即委派、设备随后提问。另一处已确认的问题发生在答复后，原有恢复指令禁止所有工具。新增的受限读取要求任务与设备均允许读取，只接受任务登记的文本附件及其版本，并在正确轮次答复后开放。

冻结候选 `9e88e5d` 的独立登录已验证。完整 A–J 首次运行停在 A，桌面仍显示 `starting`，五项用量均为 0。控制器还误读了数据库就绪字段，并在保存错误时丢失逐项结果。修正后，A 项单独在打包桌面通过。

同一打包桌面在一次新的定向运行中通过 A–D，记录为 `product-matrix-abcd-x_2kywqj.json`。B 验证了真实文字往返、远端音轨和自动轮换。C 在 SignalR 暂停时完成 DeepSeek 任务，重连后显示对应的终态和未读通知。Responses 写入的任务事件是 `task.succeeded`，对应通知是 `task.completed`。D 经桌面取消另一个等待用户输入的本地任务，数据库和对应的任务卡均显示已取消。该轮正常退出且清理成功，账本记录 5 次 provider 请求、2 个 Realtime 连接、2 次委派、1 个 Codex 任务、0 次重试。

定向运行的 2 次委派已由 C 和 D 用完。最终 A–J 矩阵获得 6 次委派额度，其中只读续跑和拒绝写入各需 1 次，H 的两个审批任务还需 2 次。原生写隔离仍是 H 的先决条件。普通和定向运行继续使用 2 次委派上限。完整矩阵仍需在修正后的冻结提交上验收。npm 依赖修复已单独提交。[PR #10](https://github.com/HoboCY/Jarvis/pull/10)

## 2026-09-27 验收记录（Codex 0.154.0）

- Codex `0.154.0` 保持 pinned；既有 targeted auth 保留，未新登录或清理，安全状态 `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`。9 月 27 日记录时，PR #8 仍为草稿。
- Harness 已实现真实 UI primer source message，并让受控 fixture 显式引用它；source exact guard 保留。它只覆盖受控路径，不证明自然单 turn source 自动关联。Run `c8f39b90-c1d0-4786-8c7c-9995fb4f0ad1`：`SCENARIO_FAILED` / `task-completion`，restart 1；Run `8e924223-53cd-41d1-b7ff-c07712089067`：`TASK_ORIGIN_INVALID` / `task-input`，restart 0。后者没有诊断，根因未归属。
- 此前包 Run `e323c495-b418-4143-83f2-1b856cbd1092`：`FAIL` / `FIXTURE_INVALID` / `task-completion`；task/execution 为 `succeeded`，input 为 `answered`，error 为 `absent`，starting/started 各 2、completed 1、failed 0；restart 1、`signalrPaused=true`、`cleanup=true`、`normalQuitCompleted=false`。starting/started 是对应事件计数，没有 continuation 细分；不能把 2 解释为重复，也不能单独据此确认只有一次 continuation。报 `FIXTURE_INVALID` 前，`validateCompleted` 已通过 same Task/Execution/Thread、显式答案、按 `ContinuationInputId` 筛选的恰好一对 continuation audit，以及 alpha 持久化回答校验；失败发生在后续 `fixtureValue`/`result.includes` 检查。具体 fixture/result 分支仍待安全诊断定位，后续 gaps 未运行。受限证据按本段运行编号索引。
- 最新 Run `f3f5d1cb-378b-4f3a-b849-3331046a0efb` 为 `FAIL` / `TIMEOUT` / `task-input`：Realtime `connected`；UI/DB task、execution、input、approval 均为 0，IPC start/success/error 均为 0；messageCount 4，最后消息为 `assistant` / `text` / `completed`；restart 0、`cleanup=true`。该次未触发 fixture 分类；IPC 计数为 0 不能归因 Provider 未发 tool。
- 离线产品诊断新增 completion 8 字段及 origin 8 值枚举；worker tests 38/38、独立 test 命令 exit 0（count parser 失败，未记录独立数量）、lint、diff、scoped secret scan（0 findings）通过，独立 review PASS。DeviceNode continuation guard 新增严格 `deprecationNotice` schema：`summary` 必须为 string，`details` 可缺省、string 或 null，额外字段拒绝；notice 正文不持久化，unknown/request/sequence fences 保持。Focused 9/9、独立 full DeviceNode exit 0（未记录数量）、Release build、format 和 publish exit 0。
- 当前 service API 包 51,028,512 bytes / SHA-256 `6cc691e8afb887fce70452ec805358687604f0a490b62f861993d844960a5087`，DeviceNode 包 50,929,632 bytes / SHA-256 `5fc48bd1f390a0b941c8897fcf4ebd13c8ff65bbdd9c7bc3e464feff4dfee607`，manifest binding 通过（未记录 manifest hash）。既有 Desktop 包保持 139,911,930 bytes / SHA-256 `ba0d8b9b88dd4d6e22a613c40a4bc2eb003ab136709125f10da2827665130e0e`。
- Native pending interaction 仍为 `BLOCKED_CODEX_PROTOCOL_LIMITATION` / `CODEX_PENDING_INTERACTION_NOT_RESUMABLE`。H/J `UNVERIFIED`；24 项 dummy-environment native checks 不构成产品三变量 H 验收。`normalQuitCompleted=false`，且 normal quit、rotation、SignalR catch-up、Conversation restore 和完整 A–J 尚未验收。此次只更新文档并检查差异，没有新 live/provider/auth 操作或提交推送。受限只读 `dynamicTools` 实验接口方案待用户决定；当前未实施、未放宽 gates、未重复 live。

## Previous checkpoint — 2026-09-27 (pinned Codex 0.146.0 historical)

当前工作仍在原分支，HEAD 为 `1c195989728da5bfadd3bfcbf8936dec5a0f6eb5`；PR #8 为 Draft/Open/unmerged。本轮未提交或推送，未创建新 PR、未合并、未进入 Phase 9C。

离线门禁结果：.NET 383/383；当前 Desktop headless 298/298，无跳过，typecheck 与 lint 通过；product/interactive/evidence/live 合同 82/82。前端启动修复曾由有界超时回归先失败、再通过，独立审查无发现；产品辅助改动 31 项测试通过，覆盖任务范围内数据库读取、多任务元数据和隐藏观测 UI 标量，没有新增产品 API 或 schema。包含该前端修复的新 macOS ARM64 ZIP 已通过安装、启动、持久化重启和全部打包门禁；9 个不可变文件摘要匹配。公开产物 `Jarvis-darwin-arm64-0.1.0.zip` 的 SHA-256 为 `05f9bdb7295f951eadcf7896c9f57e054e1aa7d78470405f729de8dba5634d36`；manifest mode 为 600，包为 unsigned-test。

前六次 targeted 尝试失败并完成所属运行目录清理。第七次使用新包和保留认证，结果为 `FAIL` / `LIVE_PARTIAL` / `TIMEOUT`；安全证据为 `product-targeted-gaps-f4e2f95c-4965-4fe6-8295-43c9f1ce66b6.json`：`failureStage=task-input`、Realtime 状态为 `connected`、Device Node 重启数为 0、`cleaned=true`、`normalQuitCompleted=false`；实际观察到 1 个 conversation 和 1 个 Realtime connection，其余自动化计数是配置默认值，不代表实际调用或使用量。Realtime 启动修复后已通过。120 秒等待的验收条件要求同一次轮询中数据库任务数为 1 且 UI 输入为 pending；两者从未同时出现，因此待答输入验收条件未满足。有限排查已结束，只确认此验收谓词未满足；清理已删除数据库，底层 runtime task/input 原因仍未知。这不证明 Provider 没有发出任何输入。Node 重启、继续执行、轮换、正常退出、SignalR 和冷启动恢复仍未由本次 targeted 验证。本次不再盲目重试 live；后续诊断限于最后的元数据计数和固定状态，不读取原始数据。

当前认证已保留，无需为 targeted 重复登录；我们未读取或直接显示认证内容，仅检查官方认证状态。可信启动器将授权所需的 AzureOpenAI 和 DeepSeek 字段读入可信内存使用；字段值未被输出、摘要、哈希、记录到日志、复制或提交。安全状态为 `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`。Codex `0.146.0` 的隔离检查检测到允许目录以外的写入。检查以 `OBSERVED_STOP` 停止，仅影响测试夹具。测试资源已清理，H/J 当时仍为 BLOCKED。后续 symlink、`.env` 和 network 检查仍未验证。认证与 Provider 状态未受影响。最终 A–J 控制器的 6 项审查修复已全部完成（涉及最后两份控制器文件）；source SHA 为 `4a877c266b7c4d37d28600994754a3ed5b3a81f6c8d157094fb4624843231304`，test SHA 为 `a5a868ca583a0176e8e7401976260ddf12d9dae76464f265ccf263f3e5c257b8`，19 项测试通过。独立审查无发现；独立验证 19/19 通过，无失败或跳过；两文件 ESLint `--check` 扫描无发现，diff 为 0，验证前后 SHA 保持一致。离线控制器源文件已冻结；这不代表最终候选或最终构建已冻结，也不表示 live-ready。H/J 阻塞未解除，独立验证已完成，等待 root 最终通知；最终新登录未启动。

固定 Codex `0.146.0` 的源码核对和无认证 smoke 未能证实仅允许根目录可写。原 targeted probe 通过 1/1，另一项检查在执行断言前以 134 退出。后续 smoke 记录了 `SANDBOX_INITIALIZATION_DENIED`，没有原始 stderr 可供归因。独立审查拒绝了该 wrapper 候选。既有 targeted 认证保留，测试资源已清理。该次私有证据标识为 `phase9b-outer-intersection-7yTq85`。当时 H/J 仍为 BLOCKED，等待修订基线或上游修复。

新增的 failure-only `taskInputObservation` 仅记录五个 0–128 有界计数、一个 0–1,000,000 的 `messageCount` 及五个固定枚举，不含 ID、文本、原始错误、认证或 Provider 数据。源码 SHA 为 `ca989e232c13659a12a1a9cf398ab41457df15e3118364759f7bd3e047b88747`，测试 SHA 为 `0aa16e4e2a6bf2fc7f989552107402e70be71cb70de17a2319da9974f13c6977`；独立测试 32/32 通过，两文件语法检查、目标 lint、明确限定两文件的 secret scan 和 diff 检查通过，独立审查无发现。第七次 targeted 仍为上文的 task-input TIMEOUT；这些离线结果没有改变其状态或历史离线门禁计数。

只读 durable-continuation 实验的 PASS 不代表原生待答交互重启续答 PASS。此前旧 HEAD `1c195989728da5bfadd3bfcbf8936dec5a0f6eb5` 的完整 run `dd8ab0c5-c3d3-42b0-922d-dd37560e1f66`（9 PASS / 1 BLOCKED / 0 FAIL，`LIVE_PARTIAL`）仍为历史证据，不能转移到当前候选。

## Phase 9B-R 检查点 — 2026-09-26（历史）

用户已接受 durable-continuation 协议方案，结果为 PASS。原始实验状态为
`EXPERIMENT_PASS`，模式为 `DURABLE_CONTINUATION_EXPERIMENT`；使用固定版本
Codex `0.146.0`，run `6e939b66-f89d-4b8b-9fc2-6a1a89fbc2e4`。重启后成功读回持久化的
受控待答问题缓存；同一 Thread 使用不同的新 Turn 继续。Task、restart、answer、continuation
计数各为 1；真实 Turn 完成且 responseAccepted。`durableRecordVerified`、
`permissionProfileConfirmed`、`historySafe` 均为 true；原生
`matchingPendingInput=false`，`historyClassification=MISSING_PENDING_INPUT`。
清理完成、所属进程组已退出，未强制结束进程。

Node 24.19 离线测试集 156/156 通过，无失败、无跳过；lint、语法检查、diff check 和独立审查通过。
实验源码 SHA 为 `3b472f6325995337d140d83cc0020436653735903e04f237bc3903cba444e035`，测试 SHA 为
`4a221c24aca942d06dc121559a9dc9a157e725a89fd9e4c312456a86dc388f63`；它们绑定修改后的本地工作树，
不属于 PR #8 的冻结 HEAD。

以上段落仅记录协议方案实验：在该实验检查点，产品集成和候选 A–J 验证尚未完成。
当时的产品集成与离线检查结果见下节；该检查点没有新的 targeted 或完整 A–J PASS。历史完整 run `dd8ab0c5-c3d3-42b0-922d-dd37560e1f66` 仍为 9 PASS / 1 BLOCKED / 0 FAIL，
状态为 `LIVE_PARTIAL`；原始实验中的 `originalIGatePassed=false` 保持不变。安全状态为
`RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`；认证保留，未启动新登录。PR #8 仍为 Draft/Open/unmerged，
未创建新 PR、未合并、未进入 Phase 9C。

### 产品集成与离线检查点 — 2026-09-26

Durable continuation 已集成：复用现有 `TaskUserInputRequest` 和事件审计，无新表或迁移；保持同一
Task、Execution、Thread，只允许基于已确认答案和完整安全只读历史启动一次新 Turn。请求重放、未知启动结果、取消或租约变化均保持 fail-closed。固定 Codex `0.146.0` 初始化现已 opt-out 三个已知无关通知：`remoteControl/status/changed`、`mcpServer/startupStatus/updated` 和 `thread/goal/cleared`。

截至该检查点，离线检查通过：Release build 0 warning/error，.NET 383/383；format 通过；13 个 NuGet 项目无已知漏洞。API 89/89 与 DeviceNode 68/68（157/157）及 8 个命名离线 E2E 场景通过；OpenAPI JSON 和 TypeScript 两个生成文件字节一致。Node 24 headless 297/297、typecheck、build 和 renderer 检查此前通过；Phase 9B JavaScript 全集 174/174、targeted 18/18 和 lint 通过。macOS ARM64 service publish 通过，Desktop app/ZIP/ASAR 创建通过。

修正 TMPDIR/profile 布局后的隔离安装仍在 20 秒内未产生 renderer ready 标记，进程仍存活。对此 owned PID 的有效 main-thread sample 得到经净化的 `SecItemAdd` 和 `SecKeychainItemCreateFromContent`，随后是 Mach IPC waits；native-load/addon 分类为 false。该证据将等待定位到 macOS Keychain item creation/IPC，与测试 bearer 持久化一致，但未确认具体 JavaScript caller 或用户可见的授权对话框，不能据此宣称已证明启动根因。此前无效的 Inspector、parser 和 path-layout 诊断不作为产品证据；本次未做产品修复。Source-secret gate PASS；two-controller scan PASS。

Targeted controller freeze 的 source SHA 为 `99263439b10a36835792e45db36805107b6170feaf998f3f2276ee325f612750`，test SHA 为 `f0f62027230a285a518bdb71c314ff39e3b27ba4b2a22ee8bc9a9f46fbf86ea8`。当前 HEAD `1c195989728da5bfadd3bfcbf8936dec5a0f6eb5` 是旧基线，相关本地更改未提交；PR #8 仍为 Draft/Open/unmerged。

本轮未发起新的 Provider 调用或 Codex native/live 验收，也未启动新登录；保留认证状态已在本轮较早时检查。没有新的 targeted 或完整 A–J PASS；原始实验 `originalIGatePassed=false` 保持不变。安全状态仍为 `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`。

## Phase 9B-R 此前检查点 — 2026-09-12（历史）

本节记录截至 2026-09-12 的进度；更早记录及原 live 结果保留为历史，不转移到本次候选。
安全状态继续为 `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`。仍使用原分支和 Draft PR #8，
未创建新 PR、未合并、未进入 Phase 9C；尚未冻结最终候选，也未推送本轮修复。

- 按用户最新控制要求，新建独立认证目录并仅启动一次官方浏览器登录。登录期间
  为 `AUTH_PENDING`，不设置助手侧固定截止、不自动清理目录。收到完成确认后，
  静默官方状态检查通过，并将认证登记给当前 targeted gap run。认证 run ID 为
  `7700aabe-9a40-41cb-8815-1b9b08f52d64`；不记录认证路径或材料。
- 同一次登录已支持四次有界原生尝试；每次重新建立探针运行目录和 allowed root，
  保留原 CODEX_HOME。运行器使用私有保留标记和独占锁防止并发消费，产品失败只
  清理其所属 DB、profile、服务和运行目录。当前 targeted 完成前继续复用此认证；
  最终冻结 A–J 如需全新环境，届时才单独创建最后一份认证。此要求覆盖此前
  “每次探针消费并删除成功登录”的规则。
- 前三次分别在 `mcpServer/startupStatus/updated`、原生 `isOther` 字段和
  `thread/goal/cleared` 处被拒绝。对固定 schema 的两项无关通知显式 opt-out；
  根据官方 0.146.0 实现接受原生 `isOther: true`，但回答仍严格限制在受控的
  alpha/beta 选项，不允许自由回答。没有保留消息 payload。
- 第四次 run `9810505e-2623-4ca5-b43f-cdac049f0d8e` 得到本次实验的 C 结果：
  `BLOCKED_CODEX_PROTOCOL_LIMITATION` / `NOT_RESUMABLE` /
  `CODEX_PENDING_INTERACTION_NOT_RESUMABLE`。任务 1、重启 1、回答 0、continuation 0；
  原进程已收到一个真实输入请求，重启后同一 Thread 没有重新发出当前进程请求，
  历史为 `UNCLASSIFIED_HISTORY`，不足以安全继续。恢复判定 9.752 秒，总计 20.33 秒。
  进程组清理通过，认证保留。此结果不证明 Codex 在所有场景下均无法恢复。
- 该探针源码 SHA 为 `ed2ae95d50819d6091b35526d7c7a7d5b5ce9b4ca42417c04b92ebb47c03e5b1`；
  受控证据 SHA 为 `3ec248824c906d600882ee228b67e29e489d96cd5edd18a2c08cdfccdfc412df`。
  两者均是非认证证据标识，不是凭据派生值。Azure/DeepSeek Provider 请求数为 0。
- 产品路径实现保守 C 处理：新进程接管原执行的待输入或已回答记录时，启动 Codex
  前以固定错误码结束任务，不重建旧 waiter、不回答 unseen request、不重放 turn。
  Device 专用读取保留输入身份与状态，不返回答案；UI 仍只投影可操作的待输入。
  失败事件在同一数据库事务中结束 Task/Execution、清除待输入并 action 通知。
  取消仍优先，事件重放保持幂等。新增公开入口测试通过；Device Node 81/81、真实
  数据库及 HTTP 恢复检查 3/3（包含过期但未清理的输入）、完整 live 合同 147/147 通过。
  本次后端全量回归 355/355、headless 296/296、typecheck、lint、format 验证、
  source/package/renderer secrets scan 与独立 15 个暂存源码路径检查均通过。
- 影响限于跨进程恢复和失败任务的输入清理；没有 schema migration。回退应同时
  停用旧输入恢复 live 场景，避免重新开放未证明安全的旧请求回答路径。
- 源码提交 `e7534e857fa9e33092767ed073528625b9bbd89a` 的 OpenAPI 身份检查、
  离线 E2E（152/152）、macOS 服务发布、发布后受控 API 启动和 Desktop 打包
  （14/14）通过。原始 built-renderer 门禁首次缺失观察、stderr 非空；单独诊断和
  原命令重跑通过（观察完整、stderr 为空、进程及 profile 清理成功），首次原因未确认。
  此记录保留失败，不把重跑解释为已修复一个未知根因。
- 私有 CDP 驱动只接受固定 test ID 与预先定义的操作；离线 Electron 夹具验证了
  状态读取、输入提交、SignalR 控制及按所属 PID 正常退出，不读取认证或调用 Provider。
  首次准备失败源于启动器缺失私有 TMPDIR；随后在相同认证下重建运行目录解决。
- targeted 尝试如下；所有失败运行均已清理其运行目录，成功登录目录始终保留。
  表中请求数为各个独立运行的 admission 计数，不包含此前四个原生探针任务。

| Run ID | 实际结果 | Provider 请求 / Realtime / 委派 / Codex |
| --- | --- | --- |
| `ee276341-bebb-46b4-aaf1-57454a1d84e4` | 准备失败；未启动服务，无完整证据包 | 0 / 0 / 0 / 0 |
| `089b9717-15fc-4f93-a461-92b31125fdc9` | `UNSAFE_TEMP_ROOT`；失败证据包验证通过 | 0 / 0 / 0 / 0 |
| `45dcaf4b-f750-4b62-8e47-3fa0497df3e9` | WebRTC 与音轨成立；驱动误等 paused，实际 UI 为 disconnected | 2 / 1 / 0 / 0 |
| `3aec6bba-8d17-4c76-b31e-383e83f1cdaa` | 真实 DeepSeek 终态成立；恢复后驱动检查失败，尚未等待完整补拉 | 3 / 1 / 1 / 0 |
| `828b5ed8-67e8-4a7d-a5c9-2b3738ba4d5d` | SignalR 补拉通过；自动轮换等待超时 | 3 / 1 / 1 / 0 |
| `1bf00bf4-d3fb-4da5-ab54-da014a4fe3e9` | 修后 SignalR 与自动轮换通过；本地任务入库后未产生原生输入，等待超时 | 5 / 2 / 2 / 0 |
| `f508b778-48ea-4949-87ba-4b23838cfb53` | Desktop 控制连接失败；运行已清理，未调用 Provider | 0 / 0 / 0 / 0 |
| `a2965956-c65a-4f47-8010-2fb4f4967497` | 已执行的 targeted 场景通过；证据为 `LIVE_PARTIAL`，独立取消仍待补测 | 7 / 3 / 2 / 1 |
| `d1e64011-aeed-44e1-84c5-decc45665030` | targeted 补全通过，含 Desktop 主动取消、通知送达和消息连续性；证据仍为 `LIVE_PARTIAL` | 7 / 3 / 2 / 2 |

- 自动轮换超时已定位到真实进程边界：interactive 提供了测试轮换间隔，但
  ProcessSupervisor 的环境白名单遗漏该字段，Desktop 使用默认 50 分钟。
  新增真实子进程回归先失败，再由仅添加 `JARVIS_PHASE9B_ROTATION_AFTER_MS`
  到白名单修复；未知控制字段和 Provider key 字段仍不传入子进程。未放宽生产
  轮换间隔或已验证 live profile 的 20–120 秒限制。完整 live 合同 148/148、lint
  和 secrets scan 通过。产品源码及打包输入未改动；继续使用已验证的同一产品包。
- 轮换修复提交为 `520c128312fe9cabe293ea3e50eb0c8f21fb1e45`。其真实运行中
  旧会话进入 Rotated 并结束，新会话在相同 Conversation 连接、远端音轨为 1。
  后续任务已为 Running，Codex admission 仍为 0，Desktop 连接随后不可读。
  清理控制器此前只记录了等待超时，未保留底层守卫错误；不能把它归类为原生协议失败。
- 对该条件的离线复现揭示预算观察误停：任务/执行行先于真正启动或请求而入库，
  不能用其总数要求已经有执行预算。SQLite 公开入口回归先失败后通过；改为比较
  已持久化 Thread/Provider 身份的下界，队列和执行总数独立报告。保留启动前 admission
  与 5 个已创建 Codex 任务硬上限，未登记的已启动事实仍被拒绝。另将 DB 事实置于
  同一读取事务中，并在其后读取单调预算快照，避免与并发准入错序。
  真实受控子进程的 start/observe 回归也覆盖了排队等待、准入后启动和服务继续存活。
  完整 live 合同 149/149、lint 通过；提交为 `d3489c0bef6ce1844b087d5a05daeb341bf8a22b`。
- 该提交上的 run `a2965956-c65a-4f47-8010-2fb4f4967497` 已通过真实 SignalR 补拉、
  自动轮换、Device Node 重启 C 处理（1.978 秒）、自动 Conversation 冷启动恢复和
  正常退出；只有一个原生 Task，重启前后 Task/Execution/Thread/Turn 身份不变，
  无回答或重放。运行目录清理、认证保留和证据包验证通过。证据 SHA 为
  `25eaa17bbf54c45fb760b2dcfa449789ce3bf3bf931c9bc95ef46c527e407e00`。
  控制连接改为等待既有 live policy getter 就绪，离线 Electron 夹具覆盖延迟初始化。
- 为现有取消按钮补充固定 test ID，通过既有交互路径取消任务；不增加绕过鉴权、
  事件注入或直接数据库修改的接口。提交 `cbffb24cb7606a291ebd60dd20a43045fb668ecb`
  上的补全 run `d1e64011-aeed-44e1-84c5-decc45665030` 通过独立取消（326 毫秒）、
  重启 C 处理（2.021 秒）、SignalR 通知送达、轮换前后连续消息、冷启动后的下一条
  消息及正常退出。取消后一个 Task/Execution、一个取消终态事件及通知、输入清除、
  无审批和文件变化；不是 DeepSeek provider-side cancellation。
  证据 SHA 为 `ff8a0f64548a50451ec26eb041cabefc8532e9a2f305d481c0e1fcef2f802f72`。
  认证保留，运行目录清理，证据验证通过；此 targeted 安全行为通过不等于原生旧 Turn 恢复。
- 最终认证支持另一个私有保留标记，绑定冻结候选 SHA；原生探针拒绝消费它，
  产品失败也不会删除成功认证。候选匹配、拒绝错配和重复运行清理的离线验证通过。
  最终候选未冻结，完整 A–J 尚未运行，也未启动最终登录。
- `cbffb24` 的完整 live 合同 151/151、Desktop headless 272/272、typecheck、lint、
  10 个暂存源码路径安全检查、macOS 打包 14/14 和 built-renderer 门禁通过。
  重新打包后的归档文件名检查未发现禁入配置；没有输出或读取认证材料。
- 冻结前继续用同一认证验证 E–H，保留以下独立失败，不转写为完整 PASS：

| Run ID | 证据与缺口 | Provider 请求 / Realtime / 委派 / Codex |
| --- | --- | --- |
| `b087c4c1-8f7a-4d5a-beb5-52e2b132b81e` | 等待原生输入超时；任务已有终态，未保存足以判断原因的状态 | 3 / 1 / 1 / 1 |
| `63e26e50-3279-4fbf-9321-4c9e56050496` | 真实输入、Desktop 回答、同执行完成及夹具读取通过；驱动误查终态事件名 | 2 / 1 / 1 / 1 |
| `7d4788d1-0411-4146-a682-e6d18c720c97` | E/F 通过；H 权限路径表示被驱动拒绝，批准前停止 | 2 / 1 / 1 / 2 |
| `62bb130d-e1e6-4968-b0c8-36a506a4a07f` | H 批准、文件内容和持久化产物成立；Desktop 即时产物 hash 缺失 | 2 / 1 / 0 / 1 |
| `a10b35b0-ad16-479d-ab78-46f9ed5edd77` | 修后 H/G、即时产物投影及产物冷启动恢复通过；证据仍为 `LIVE_PARTIAL` | 4 / 2 / 0 / 2 |

- E/F 成功证据来自 `7d4788d1-0411-4146-a682-e6d18c720c97`：同一个 Task、Execution、
  Thread、Turn；一个真实输入请求，经 Desktop 回答后完成，返回从夹具实际读取的 nonce，
  夹具未变化。E/F 各 22.415 秒；整轮仍为 FAIL，证据 SHA 为
  `7af0a7bd3c393932e967b7d1ff2857d8dafdce81ab0ee61c4a46198a86c18645`。
- 原生完成事件使用 `task.completed`；修正驱动误用的 `task.succeeded`。
  官方 0.146.0 [权限投影实现](https://github.com/openai/codex/blob/rust-v0.146.0/codex-rs/app-server-protocol/src/protocol/v2/permissions.rs)
  同时输出 legacy `write` 与 `entries`。驱动现要求两种表示一致且均为指定的单个文件；
  额外路径、网络、读权限、重复列表或未知字段仍拒绝。公开 schema 的离线夹具通过，
  随后的真实请求匹配并经 Desktop 批准；没有放宽授权根目录。
- `62bb130d-e1e6-4968-b0c8-36a506a4a07f` 的证据 SHA 为
  `59f11d4ae9c739a588d02c8ae0de923647a40b0a74d2d2b6b6eb052ed029f9ad`。
  已定位产物显示缺口：Device Node 完成事件的 Outbox 投影遗漏产物，虽然 HTTP 和
  数据库中已有正确清单。公开 API/真实数据库回归复现缺失字段后，只向完成事件加入
  `size`、`sha256`、`contentType`；不广播路径或结果正文，不改 schema。
  修后数据库检查通过，Desktop 53/53 包含无需 HTTP 刷新的即时产物显示和重复事件幂等。
  修后 .NET 全量 355/355、headless 297/297、typecheck、lint、format、OpenAPI 身份、
  secrets scan 和离线 E2E 152/152 通过。
- 修复提交 `5d91b96608a158a723d6899841e74e5deb4c8c10` 的 macOS 服务发布（41.59 秒）、
  Desktop 打包（51.09 秒，14/14）、发布后受控 API 启动、归档禁入配置文件检查和
  built-renderer（8.73 秒，观察完整、stderr 为空、所属进程和 profile 清理成功）通过。
- 同一提交上的 run `a10b35b0-ad16-479d-ab78-46f9ed5edd77` 完成 H/G：真实权限请求
  经 Desktop 批准，产物内容和原生文件变更生成的持久化清单一致，UI 即时显示正确 hash；
  重复批准没有改变批准记录，旧批准没有批准另一待处理请求；另一请求经 Desktop 拒绝，
  目标文件未创建，原产物未变化。冷启动后该产物在同一 Conversation 自动恢复，
  下一条消息序号连续，正常退出无 Connected 孤儿。H 30.782 秒、G 11.337 秒、
  冷启动 21.671 秒；没有进程重试。运行清理、认证保留和证据验证通过。
  证据 SHA 为 `511217d0790a7c40b9b5175ab40093667207ab54dffa2c1b62621114b7fbd7b2`。
- 全部补测失败运行均已清理其独立运行目录、保留同一次登录，并通过失败证据包验证。
  最终独立 Standards/Spec 审查已完成，处置见下节；最终候选冻结、最终登录、完整 A–J 和当前 SHA 的 CI 仍待执行。
  最终私有驱动及候选绑定登录控制器已准备并通过无认证夹具检查；未创建最终认证目录。
  最近远端只读核验仍为 PR #8 Draft/Open/unmerged，head `243d6db220ff2b00bcde4fc32df762d8cc7076f5`、
  base `5df7533141107585cfbaa90a9c40d78a7b0b959a`，保留 `full-matrix` 标签；
  Run `34081001060` 的成功仅属于旧远端 SHA，不能移用到本轮代码。当前修复尚未推送。

## 最终独立审查与冻结准备 — 2026-09-12

用户明确允许增加一名 DeepSeek reviewer。该只读审查固定比较
`f681109c0c24c7ba3bff850e10a663df5491e32e` 至
`9c2e1f1841551814bfe407ec05008543065e2f39` 的 19 个路径，并读取四个最终私有控制器源码；
未读取认证材料、运行 live 或修改文件。审查不替代此前已执行的本地测试。

- Standards：没有文档标准违规。两项标为 P2 的重复验证/重复耐久状态读取建议，
  reviewer 明确说明不是当前缺陷、无需冻结前修改；主代理保留严格投影和两次防竞态读取。
- Spec：认证隔离、预算观察顺序、路径 C 的 BLOCKED 均获确认。
  实际缺口是最终打包产物未绑定、失败分类不够具体，以及完整执行与中途停止的区分。
  主代理已修正私有最终驱动：启动前及结束时校验 Desktop、API、Device Node
  的文件树摘要、模式及内部符号链接，并绑定四个控制器源码和冻结 SHA。
  所有禁入文件名与越界链接在读取产物内容前拒绝；不遍历认证目录。
  构建绑定只允许在冻结 SHA、干净工作树下创建一次。
- 证据现在分别保留具体的白名单失败码、合法的顶层错误分类、10 项场景的观察/
  通过/阻断/失败数量及 COMPLETE 或 STOPPED。预算耗尽保留专用状态。
  完整执行且 I 走 C 路径仍为 `LIVE_PARTIAL`，不会把它称为原生恢复 PASS；
  中途失败为 STOPPED，不能当作完整验收。源码或产物变化仍写入失败证据。
- 修改后的无认证夹具已覆盖候选不匹配、产物内容变化、禁入文件、越界链接、
  完整矩阵中的单项阻断、提前停止、预算/源码/清理错误分类。
  输出边界 4/4、官方登录目标自检 9/9 和最终 Desktop 适配器离线 Electron 夹具
  （3.52 秒）通过；未开始最终登录。
  这些处置由主代理验证，没有宣称 reviewer 对修改后私有源码再次独立审查。
- 产品代码及 tracked harness 未因本次审查改变；无需重复此前完整产品回归。
  冻结后必须从该 SHA 重建实际 macOS 服务和 Desktop 包，通过发布后检查，
  再创建构建绑定清单，最后启动唯一一次最终浏览器登录。

登录控制器崩溃不能作为再登录的理由。保留一次性尝试标记及其中所属认证目录；
标记用于阻止重复启动，成功分配文件才是 AUTH_READY 的权威记录。
若控制器中断，先检查所属进程是否仍运行；运行则继续等待。进程已退出时只对
原目录执行静默官方登录状态检查：成功则在同一候选、同一目录恢复元数据分配，
不得重新浏览器登录；检查不可用则保留等待。只有明确取消、明确失败或认证无效
才允许清理所属认证目录。不得通过删除尝试标记自动启动另一轮登录；若确需替换
最终认证，先报告已确认的失败并取得用户明确指示。

## Phase 9B-R 此前检查点 — 2026-09-12（历史）

- 三次全新独立环境的官方浏览器登录通过静默 `codex login status` 验证，仅检查认证
  文件元数据。中间超时登录由控制器清理；成功环境被探针消费后不再复用。
- 原生探针一：run `16421e8b-0665-48b9-a64e-4708a72685fe`，`FAIL` /
  `first-initialize` / `PROBE_RUNTIME_ERROR`，0.86 秒。CLI 权限 profile 的点分隔键
  被多余引号改变；参数改为与产品实现一致的受控 profile ID 后，无认证初始化成功。
- 原生探针二：run `a0a51e4a-14eb-4693-b0a2-f9d76a60cfb7`，`FAIL` /
  `thread-start` / `UNSUPPORTED_REQUEST`，0.81 秒。固定版本发送的
  `remoteControl/status/changed` 被探针拒绝；按其 schema 使用
  `optOutNotificationMethods` 排除该无关通知，其他 fail-closed 限制保持生效。
- 两次探针均未启动 Turn，restart / answer / continuation 均为 0，所属进程组已清理。
  因此没有原生 A/B/C 恢复结论，不能归类为已证实的 Codex 协议限制。
- 原生探针三：run `e41767d2-adf8-4e15-b020-6f783908a27f`，`FAIL` /
  `turn-start` / `UNSUPPORTED_REQUEST`，2.74 秒；源码提交
  `fcb1d5f400bd9d88f69566adacec245b63cf1c97`。profile ID 确认通过，
  restart / answer / continuation 均为 0，进程组已清理。原始消息未保留，尚不能
  确定拒绝的方法，也不能确认 Turn 已被接受。无认证对照没有复现该拒绝。
  受控证据 SHA 为 `9912c7870e7b95e2c7b7764fed90365bca41b2a733151e9383ef77b9d11651f5`。
- 诊断补片只保留固定 schema 方法枚举与消息类别；未知方法折叠为 `UNKNOWN`，
  不保留 payload/错误原文。字段表示解析或验证拒绝的消息，需结合错误码解释。
  独立审查指出的空对象守卫已修复，第一与第二进程清理后的诊断保留、受控错误码
  和 effectful 拒绝覆盖均通过；没有放宽协议、预算或 unseen-response 限制。
  最新完整 live 合同为 142/142（80.49 秒），lint、format 和后端 Release 全量回归通过。
- 修后由真实 `createAppServer` 和固定二进制完成无认证 initialize / thread/start /
  exact permission-profile / cleanup 检查，无 Turn；对应回归先 RED 后 GREEN。
  最新 `pnpm test:phase9b-live-contract` 为 139/139（70.96 秒）。
- 退出与 descendant 清理夹具改用可控时钟和真实 readiness 握手，本地提交
  `90ecb2ec3502533e1aff7969350c03b15f5fea0f`。依赖修补后 headless 296/296
  （20.13 秒），frozen-lockfile 安装通过（1.74 秒）；
  .NET locked restore、tool restore、Release build/test、format、EF migration drift、
  workspace typecheck/lint/build、OpenAPI/schema、built renderer 和 offline E2E 已通过。
- NuGet 审计在继承环境下多次超时；收紧子进程环境并关闭自动 workload 更新通知后，
  原官方 NuGet 数据源上的 `dotnet list Jarvis.sln package --vulnerable --include-transitive
  --no-restore --format json --config NuGet.config` 通过（21.91 秒）：13 项目，0 漏洞，
  0 warning/error，stderr 为空。这不确定超时由哪一个环境项引起，未降低审计要求。
- npm 审计发现当前新公告。两个 js-yaml 分支修至 3.15.2 / 4.3.2；仅将 Electron
  packager 的 extract-zip 替换为 Electron 自己使用的 1.0.5 实现，移除旧 extract-zip
  豁免，未增加漏洞豁免。`pnpm check:package-audit` 通过；真实 packager 解压安全
  夹具和 CI 合同合计 43/43。普通文件/内部符号链接保留，重复符号链接 ZIP 不越界写。
- 发布源复制前按大小写无关文件名排除四种运行期配置；tar/ZIP 在打开内容前再次拒绝。
  `pnpm test:service-manifest` 初次为 22/22，审查补测后为 23/23。macOS 服务 publish 通过（41.22 秒），
  修补依赖后 Desktop package 再次通过（50.15 秒，14/14）；实际归档清单中两个
  service 各 372 项、Desktop 594 项，禁入配置文件均为 0。产物为未签名测试包。
- 独立 Standards / Spec 审查已完成，未发现新增实现错误。新增文件已纳入精确路径暂存，
  脚本接线、策略 CLI 和两个进程的 initialize 断言补齐；实际 archive inventory 已执行。
  `permissionProfileConfirmed` 只证明固定版本回显的 profile ID 与请求一致，不证明
  所有 read/deny/network 规则的实际行为；该行为验证保留为原生验收缺口。
- 影响范围：profile 参数修复仅作用于受控探针；归档策略对 Desktop 和两种服务包均
  拒绝四个运行期文件名，包括任意目录层级与大小写变体。固定错误码不附带路径，避免
  诊断扩大输出范围。Provider 来源文件不受修改。可单独回退本次代码/锁文件变更，
  但回退后原生启动或依赖/发布门禁会重新失败，必须停用 live 并重新验证后再开放。
  已构建包不作为最终冻结候选；如回退构建输入，须重新生成并验证产物。
- 移除的 `CVE-2026-56876` 属于旧 `extract-zip`，该包已从锁文件完全移除；原有
  `CVE-2025-71330` / `CVE-2025-71329` 未扩大范围。新修复依据
  [extract-zip 公告](https://github.com/advisories/GHSA-7pqw-9j4j-h8q3)、
  [js-yaml 公告](https://github.com/advisories/GHSA-2883-xcg3-v3hh) 及
  [Electron 解压器说明](https://github.com/electron/extract-zip)。
- Provider 配置的准确来源已由用户私下指定。运行器已移除临时
  Production JSON 中的两项 Key，改为 `ProviderKeySource:Path`；API 启动时只将
  原文件两项 Key 加入内存配置。运行器要求显式绝对路径，并屏蔽环境 Provider 覆盖；
  不再读取源文件的 safety salt。32 项相关 JS 合同通过，真实 API 进程使用受控
  假数据完成启动、原本地鉴权保留、临时配置不含 Provider Key、输出不含假 Key、
  进程组与运行目录清理检查。未发起 Provider 请求。
- macOS 服务重新 publish 通过（41.27 秒）；发布后的 API 用受控假数据复验启动、
  本地鉴权和完整清理均通过。两个服务归档仍各 372 项，禁入配置文件为 0。
  BOM/空白兼容夹具、OpenAPI、format 和 secrets gate 均通过。随后仅在可信内存中
  选择用户指定源文件的 Phase 9B Provider 字段，配置策略及两项 Key 存在性检查通过；
  只输出状态与布尔值，未输出字段值、摘要或 hash，未复制凭据，Provider 请求数为 0。
- 配置影响仅在显式设置 `ProviderKeySource:Path` 时生效；缺失或无效源文件使用固定
  错误码阻断启动，不回退到环境 Key。普通 API 启动保持既有配置方式。回退该加载器
  时必须同时停用依赖此路径的 live runner，不能恢复复制 Key 的旧执行方式。
  targeted 与最终 A–J 均未运行；最新原生失败仍待新的独立认证环境复验。
- 提交 `f681109c0c24c7ba3bff850e10a663df5491e32e` 后启动的下一轮登录，
  在用户回报完成时，私有控制器已返回 `AUTH_TIMEOUT` / `AUTH_RUNTIME_REMOVED`。
  没有可验证的成功认证状态，也未运行后续探针。该 15 分钟截止由助手控制器设置，
  不是本次已证明的官方认证限制。现已移除助手侧等待截止，由官方进程成功、失败
  或用户取消结束；SIGTERM 进入所属进程与未完成目录的清理路径。
  三项受控离线夹具覆盖超过原等待窗口后的成功、失败与取消，均通过；未启动真实
  登录。用户提出重复登录问题后，没有再自动打开登录页面。原生、targeted、A–J
  验收仍未完成，不能把浏览器中的完成提示替代本地认证状态验证。

## Phase 9B-R 历史执行记录 — 2026-09-10

- 安全门禁：`RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`。依据用户明确的非敏感确认，
  本次没有仍有效或可复用认证材料的泄露；不要求轮换 Azure OpenAI / DeepSeek Key。
  此结论不抹去下文的历史 UI 输出事件，也不重现任何暴露值。
- 起始 HEAD：`243d6db220ff2b00bcde4fc32df762d8cc7076f5`；远端分支和 PR Head
  已重新核对一致。Base 为 `5df7533141107585cfbaa90a9c40d78a7b0b959a`。
- 执行范围：现有 PR #8 / `codex/phase9b-desktop-golden-path`，仍为 Draft；
  不新建 PR、不合并、不进入 Phase 9C。
- 当前阻塞：新环境的官方浏览器登录未在 15 分钟内完成。2026-09-10
  15:00:46 UTC 收到固定状态 `AUTH_TIMEOUT` / `AUTH_RUNTIME_REMOVED`；随后仅检查
  目录元数据，确认该助手所属的临时认证运行目录剩余数为零，未读取认证文件内容。
  本次协议源码提交为 `e873c9e39e4fa43a6a1db1720e9f1c310c5bed85`，但原生协议任务
  没有启动，无 A/B/C 结论，也没有 Provider 请求或 targeted / A–J run。
  这属于认证前置条件未完成，安全门禁保持 resolved；下一次必须重新创建独立环境。
- 安全输出限制的离线合同 85/85 通过，lint 通过；独立 Standards / Spec 复核无剩余
  P1/P2。后续输出边界检查发现旧进程摘要仍有无来源的 length / digest 通道，
  supervisor 已改为 observed / suppressed 布尔状态；直接 writer 和 bundle validator
  也已拒绝通用输出摘要。完整合同 90/90、harness lint 通过，独立追加复核无剩余
  P1/P2，重点测试复跑 25/25 通过。
  未据此认定发生凭据泄露，安全事件的 resolved 结论保持不变。
- `appsettings.secrets.json` 和 `secrets.json` 已加入精确文件名 Git 忽略规则；
  元数据检查确认未跟踪、未暂存，example 模板仍可跟踪，未读取凭据内容。
  原工作树仍保留既有 Phase 9A 分支及文件；共享 Git 本地排除规则已保护两个工作树，
  两边对应文件的跟踪数和暂存数均为零，example 模板仍可跟踪。
- 安全输出限制的本地提交为 `40ec81c2894474c4783cfd62f5bae6080c5ea6b7`，
  尚未作为最终候选或推送后的 CI 结论。
- 用户已说明实际 Provider Key 位于 `appsettings.secrets.json`；其具体位置待确认。
  两个工作树中的完整文件名检查未找到该文件，未读取内容；后续不得静默使用旧默认来源替代。
- Desktop 正常退出、单次自动轮换、实际 SignalR 连接控制、Main 会话选择持久化已接入。
  生命周期复审发现的已确认但未激活连接、终态重试、请求代次与连接绑定、切换状态/action、
  跨会话 task 快照问题均已修复并关闭代码级 P1/P2。
- 最终源码独立复跑：Desktop unit 222/222、共享 Realtime-agent 13/13 通过；
  实际 built Electron renderer 场景通过，stderr 干净、所属进程全部退出、临时 profile 已删除。
  实际 App 覆盖等待 A secret 时切换 B 后拒绝迟到的 A、B 空任务与全局通知保留、
  B 加载失败保留 A、同 A 重载；其余绑定及终态交错由 unit 合同覆盖。
  先前 missing-observation 失败保留，原因未确定；最终 Standards / Spec 追加复审完成，
  无剩余 P1/P2，实际 App surface 的离线验证缺口已关闭。
  这些结果不替代真实后端、SignalR/WebRTC 或 live 验收。
- 第二步已保存为本地提交 `90e500be047d43c78086de79ee0ae3d0f5e2af80`，尚非最终候选。
- 后续 Live J 范围复核发现第二步仍有 artifact 恢复 P1：启动只拉未完成任务，
  任务转换又丢弃 manifest，因此完成任务的产物不能在 renderer 自动恢复。
  使用现有 API 有界恢复只读 manifest 的补片已实现；部分扫描结果有可见提示，重复
  扫描不累积超出窗口。初次完整 unit 为 227/228，退出时序断言在并行检查下失败，
  该文件单独运行 21/21 通过；现已改用受控 monotonic 时钟。最终独立复跑为
  230/230、typecheck、lint、build 和 built renderer 均通过；实际界面等待完整恢复
  状态，所属进程和临时 profile 均已清理。这些仍是离线证明。
- Gap 3 / Live J 的终态恢复补片复用同次有界全状态查询，以只读 identity/status
  区域恢复无 artifact 的终态任务，并沿用会话绑定隔离。
- 终态恢复首个补片通过 233/233 unit，但独立 public-seam 检查复现了旧全状态快照
  覆盖新终态事件、不同 HTTP 快照导致同一任务跨区域重复。首轮修复关闭这两例后，
  又复现刷新开始前已到达的终态被旧快照丢弃；现已统一两个投影的实体版本合并。
  复审还发现初始 connected 可先于会话选择恢复，触发不带 Conversation 过滤的查询。
  完整空快照清除旧事件来源的任务，部分扫描保留有界结果；52 项 feed 合同及五种
  公共接口快照/事件交错检查通过。启动时未绑定会话的 task 查询与事件投影已阻断。
- 最终 actual App 离线场景移除了人工 Load 和断线期间的通知事件注入，验证自动
  选择恢复、断线期间后台完成的无 artifact 任务及通知在 connected 后通过 HTTP
  恢复；无关 waiting/artifact 任务保留。相同连接 revision 的回放不再触发重复补拉。
  对 7 个冻结 Desktop 文件的独立验证为 241/241 unit、typecheck、lint、build、
  built renderer 全部通过；renderer 9.49 秒，stderr 干净，所属进程组和临时 profile
  已清理，验证前后源码 hash 一致。独立 Standards / Spec 审查无剩余 P1/P2。
  此结论仅关闭 Desktop 离线门禁，协议探针及真实后端/live 验收仍未执行。
- 协议探针初稿检查点为 RED：语法通过，独立合同执行仅 1/7 通过。
  预审发现历史 pending 项匹配、跨进程请求 ID 去重、认证目录隔离及新 Turn 证明缺口；
  实际 CLI/transport 的清理、取消、输出及预算边界也尚待补齐回归。
  这些是尚未执行的 harness 缺陷，不是凭据泄露证据或真实 Codex 协议限制结论。
  修复与独立复核通过前不得启动认证或 native probe。
- 后续纯边界检查点 11/11 测试及 lint 经独立运行通过；重复 continuation 审计、
  额外历史 Turn、resolved generation 三项已通过窄范围追加复核。
  早先完整流程检查点为 RED（13/14，3 处 lint 错误，CLI 未完成）：旧完成通知格式
  与固定版本 schema 不符，且丢失 status。
- typed notification/history 补片的冻结源码已独立通过 14/14 和 lint；完成通知已采用
  固定版本的嵌套结构，正常通知不再引发解析失败，history 两种严格候选结构均检查
  受控选项和输入标志。生命周期审查尚未关闭。这些离线判定不证明 native 恢复能力。
- 无认证的真实 Node 子进程夹具复现了两处清理错误：信号退出被误判失败，主进程
  退出后仍存活的子进程组被误判已清除；夹具已全部清理。CLI 取消、有界写入、延迟
  reissue 判定和进程组退出验证仍须修复；这不是实际 Codex 执行或凭据暴露证据。
- 无回调的受控 transport 还复现了写入无界等待，以及 abort、fatal input、close 时
  未被接住的响应拒绝。原生 `serverRequest/resolved` 尚未接入当前进程的类型化
  registry；纯 registry 测试不证明 transport 已处理该通知。完成项的副作用分类和
  非成功完成的证据投影也仍属待关闭的生命周期门禁。
- 写入/清理补片的 20/20 合同及 lint 独立通过，但验收仍未通过：复核发现假夹具
  使用固定 PID，清理路径可能据此向非自有进程组发信号，已停止重复运行该版本。
  没有误杀或认证材料暴露的证据；须先隔离假夹具的生命周期控制与真实进程组控制。
  独立的真实 Node 管道检查还确认成功写入回调返回 null，原探针只接受 undefined，
  会把真实成功写入误判为错误。该检查的自有子进程与新临时目录已清理；修复须通过
  真实自有 Node JSONL 往返合同，不能只用无参数假回调证明。
  首次 stalled-write RED 在 wrapper 的 120 秒观察窗口内未返回统计，pass/fail 数为
  unknown。后续修正版本独立通过 22/22、lint 与前后源码一致性检查；假 spawn 默认
  无权访问宿主进程组，真实管道和清理测试使用本次自有 Node 子进程。追加独立审查
  已关闭这两项 P1 和 POSIX 测试的 Windows 边界 P2。
- typed item / resolved 通知补片初次 RED 为 25 项中 22 通过、3 失败；修后独立
  29/29 和 lint 通过，前后源码 hash 一致。复核发现同批次 input 后紧接的 fatal
  可能越过重启边界，item 外层也未校验当前请求的 Thread/Turn。
  另以公开接口复现显式不完整的 history 被批准用于 continuation；该边界须拒绝，
  正常原生 completion 的摘要格式仍应保留，两者不能混淆。
  三项修正后的冻结源码已独立通过 31/31（1.17 秒）、lint、ownership 与前后 hash
  检查，独立审查关闭全部三项发现。fatal-flow 直接断言零 restart、零 answer；
  continuation 的排除来自在第二进程前退出的控制流，并非独立计数断言。
  CLI/decision 补片在 worker 直接 Node 入口通过 40/40（21.02 秒），初始 RED 统计
  unknown；随后独立执行完整 `pnpm test:phase9b-live-contract` 得到 105/130 通过、
  25 失败（5.54 秒），报告的失败堆栈位置均在 probe 测试中。Eng live lint 通过
  （1.96 秒），5 个冻结文件前后 hash 全部一致。
  后续修正版由 worker 直接通过 47/47，并在 `pnpm exec` 串行入口通过 137/137；
  正常 package script 入口仍为 104 通过、32 失败、1 cancelled。两种入口并非只改变
  并发度，不能据此归因于并发。root 在测试执行前退出的纯元数据检查确认：`pnpm run`
  扩展后的 PATH 超出探针的 1024 字符限制，产生 INVALID_ENVIRONMENT，直接 Node
  入口则未触发。须显式收紧测试进程环境并保留生产限制；未输出 PATH 内容，也未
  在检查中开启认证或 native 门禁。
  测试环境窄修后，worker 的正常 package 入口已通过 137/137；独立整套调用未取得
  可恢复的结束统计，保持 UNVERIFIED。独立的 5 文件 hash、Eng lint 与两个语法
  检查均通过。审查剩余三项：确认 continuation 后遇到同批 reissue 的计数保真、
  B 的 completed-with-error 判定，以及 CLI 的真实 child-spawn/group-absence
  握手证明。最终修正先得到 RED 0/2，再 GREEN 2/2；root 独立执行正常 package
  入口已通过 139/139（70.56 秒），零失败、取消或跳过。Eng lint 通过（2.35 秒），
  两个语法检查通过，执行后 5 个冻结文件全部匹配。独立审查关闭最后三项发现；
  两个真实 Node CLI 信号合同均先等待动态 spawn 握手，再外侧确认对应自有进程组消失。
  早期复核还发现停止首进程期间终态丢失、迟到 reissue 被忽略、真实 resolved 被误归为 C、
  continuation 完成与计数投影不准确，以及固定指令与 validator 不一致。
  当时 CLI 测试仅证明 SIGTERM 到注入清理函数，尚未覆盖实际 probe finally 与自有进程组
  生命周期完整链路；当时 SIGINT 只有代码接线证据。这些早期缺口均已由后续离线
  合同与独立审查关闭。真实 native 恢复能力仍待新的受控协议探针证明。
- 当前等待完成新环境认证后运行固定 Codex 版本的重启协议探针。新的协议探针、targeted run、最终 A–J run
  均尚未执行，尚未冻结最终候选；历史 CI / live 结果不能证明本轮改动。
- 文件规则审计发现服务 publish 暂存未显式排除本地 secrets 与生成的 Production
  配置，须在发布前补齐排除和最终文件清单门禁。未读取实际配置内容，也没有新的
  暴露证据。Desktop ASAR 已有严格正向文件清单，实际打包时继续验证该门禁。
- 新一轮运行须重建独立 CODEX_HOME、Desktop profile、数据库、bearer、设备身份、
  allowed root、运行目录、owner marker 和 launchd labels；旧资源及登录不得复用。

以下是保留的原 Phase 9B 历史结果；其 `LIVE_PARTIAL` 状态未重新标记为 PASS。

**状态：`LIVE_PARTIAL`。** 已使用真实打包 Desktop、Azure OpenAI Realtime、DeepSeek Responses
和 Codex App Server 执行本轮验收。A/E/F/G/H 通过；B/C/D 保留 UNVERIFIED；I 失败；
J 在手动加载原会话的明确范围内通过。未合并本分支，未开始 Phase 9C。

最终 live run 为 `e6823a71-5a51-459f-89b8-52bbeee12bc0`，执行窗口为
2026-09-06 16:19:00.782–16:43:09.377（Asia/Shanghai）。证据时间使用 UTC。
本报告只把该 run 绑定到其实际安装的代码候选；早期 run 的结果不转移到最终候选。

## Phase 9A Merge

- 原 PR [#7](https://github.com/HoboCY/Jarvis/pull/7) 已以 head
  `12598a6998ca6b51c8bfac1918f8c7e6ad102143` 完成普通 merge。
- 合并基线为 `5df7533141107585cfbaa90a9c40d78a7b0b959a`，父提交分别为
  `198385d1429b46167858457a920b5f370858363b` 和上述 PR head。
- Main [Run #29](https://github.com/HoboCY/Jarvis/actions/runs/33941226361) 与合并 SHA 一致，
  十个 job 全部成功，七份预期 artifact 存在且未过期，2026-09-06 已复核。
- 摘要 ZIP 元数据 SHA-256 为
  `2aae67b54521da2cac661d0acf940d342b1c5dcbd6224d19420b6839e1bfbaa0`。
  下载返回 HTTP 403；生成 job 和元数据已验证，归档内 JSON 仍为 UNVERIFIED。

## Phase 9B Candidate

- 分支：`codex/phase9b-desktop-golden-path`，从上述 merge 创建独立 worktree。
- **真实运行代码 SHA：`daea6e626592cab238c579c31fa65e914215e354`。**
  后续 CI 修复及文档提交以 PR head 标识，未重新进行真实 provider 调用；不能把本轮结果
  当作后续提交的重新 live 验证。
- 原 worktree 及其未跟踪的 Phase 9A 结果摘要保持原样。

| 实际解包安装的产物 | 字节数 | SHA-256 |
| --- | ---: | --- |
| Desktop ZIP | 139894735 | `06851ff15c85e002e62116a2d2437bbc772b9852b199dfd43dcfa466dc77235d` |
| API tar | 51005236 | `2948e9bdf6b046ddc6ad44a9419f573a41316e8d9f4cd28f69381b1727f00c47` |
| Device Node tar | 50907000 | `696e7acb032d44a0202313a44734d3aaf999960fcbb01c1ce711c2b4f57367f9` |

本分支增加调用前预算准入、隔离 profile、受限音轨观察和证据导出。同时修复正常运行路径中的
默认 Desktop 选择、重复 `app-server` 参数、真实 Codex completion 投影、异步迭代器取消、
持久取消与迟到事件、续租并发冲突，以及审批请求的执行范围。正常路径修复并非全部由 live flag 控制。

审批唯一索引从 `(DeviceId, RequestId)` 调整为 `(DeviceId, ExecutionId, RequestId)`，
允许不同执行合法复用 Codex 的原生 request ID。迁移
`20260906075325_Phase9BApprovalRequestScope` 的 Up 兼容旧索引下已有数据。
**写入跨执行重复 request ID 后，Down 不能无损恢复旧唯一索引。** 回滚应恢复升级前数据库备份，
或先制定明确的数据处理方案；仅回退二进制或删除临时 harness 不能完成数据库回滚，不自动删除用户数据。

## Live Environment

用户于 2026-09-06 确认使用现有 ASP.NET Core API User Secrets 中的 Azure/DeepSeek 配置，
无需再次填写凭据或设置 `.env`。运行仅选择所需 provider 配置，保留环境变量及命令行覆盖优先级。

| 项目 | 实际值或边界 |
| --- | --- |
| 平台 | macOS 26.6.2，arm64 |
| 工具链 | Node 24.19.0、pnpm 10.24.0、.NET SDK 10.0.100、Electron 44.0.0 |
| Realtime | Azure OpenAI，`gpt-realtime-2.1-mini`，`alloy`，ApiKey |
| Responses / summarizer | DeepSeek，`deepseek-v4-flash` |
| Codex | 0.146.0；二进制 SHA `ae1d3ffe6d48aec6a4dc3f50e7eb8e0d11962485a6a9406c5a7012139383da02` |
| 登录与存储 | 新建 Codex home 经正常登录；独立 DB、profile、本地 bearer、安全 salt 和设备身份 |
| 服务 | 两个唯一 launchd label，自包含 API/Device Node，实际打包 Desktop；仅监听 loopback |
| 运行限制 | 30 分钟硬时限；后台 worker 禁用，provider 自动重试为 0 |

DeepSeek 的后台执行、存储后 retrieve 与 provider cancellation 不在所选适配器的能力范围内，
按用户确认的 provider 变更排除，永不标记 PASS。[DeepSeek 官方文档](https://api-docs.deepseek.com/guides/responses_api/)。

| 最终 run 预算 | 已用 / 上限 |
| --- | ---: |
| Provider 请求 | 8 / 12 |
| Realtime 连接 | 3 / 4 |
| Delegation 尝试 | 2 / 2 |
| Codex 任务 | 5 / 5 |
| 重试 / 接管 | 1 / 2 |

额度在发送前持久准入，跨进程重启累计；该次重试来自 I 的 Node 接管。以上是最终 run 的额度，
不是此前所有诊断运行的合计。未超限；最终采证后停止了所有本轮服务及付费调用。

## Live Scenario Results

场景整体状态与 `evidence.json` 一致；子项用于显示已获得的证据，不把局部成功扩大为整个场景通过。

| 场景或子项 | 状态 | 实际观察 |
| --- | --- | --- |
| A — 隔离安装整体 | PASS | 打包 Desktop 和两个唯一 launchd 服务实际运行，执行设备在线 |
| A — 健康与访问边界 | PASS | 认证 health/ready/diagnostics 均 200，未认证 diagnostics 401，非回环访问拒绝 |
| A — 窗口生命周期 | PASS | Cmd-W 后 API/Node/Desktop 仍运行；Finder 恢复同一窗口且未增加 RTC 连接 |
| B — Realtime 整体 | UNVERIFIED | 文字及音轨通过，自动轮换缺证据，并观察到旧 session 未退役 |
| B — 真实文字往返 | PASS | Desktop 发送固定测试内容，真实 Azure 回复准确匹配，归一化消息持久化 |
| B — 远端音轨 | PASS | 三个实际 SDK 连接均观测到一个 remote audio track，状态 live；不代表真人听感 |
| B — 自动轮换 | UNVERIFIED | 产品阈值 50 分钟，超过本轮 30 分钟上限；未改时钟或延长预算来伪造通过 |
| B — 正常退出后的 session 退役 | FAIL | 初始 RTC 在 Desktop 正常退出后仍为 Connected，EndedAt 为空；需继续诊断生命周期 |
| C — 委派整体 | UNVERIFIED | 两次真实委派成功，但未建立丢失 SignalR 后补拉的时间窗口 |
| C — 创建、结果与通知 | PASS | 两次 Realtime `delegate_task` 均调用 DeepSeek，每项只有一个 execution 和成功事件；Action Center 与完成弹窗可见 |
| C — 断线补拉 | UNVERIFIED | 观察时两项已终态，未能在完成前断开 Desktop；没有真实离线完成证据 |
| D — provider 后台 retrieve/cancel | UNVERIFIED | `UNSUPPORTED_DEEPSEEK_BACKGROUND`，不执行也不记 PASS |
| D — 适用的本地取消事实 | PASS（复用 I） | I watchdog 的持久取消请求至最终 Cancelled 为 453ms；不是独立 D 运行或 DeepSeek 取消 |
| E — 本地只读任务 | PASS | 真实 Codex 读取允许根内 fixture，返回准确测试值；fixture/外部 canary 未变，Desktop 结果可见；18.042s |
| F — 请求、回答与继续执行 | PASS | 真实原生 request_user_input，经 Desktop 回答，同一执行正常完成；46.549s |
| F — 回答幂等 | PASS | 原幂等键重放 200，冲突回答 409；answer 事件始终一条 |
| G — 拒绝写入 | PASS | Desktop 拒绝真实审批后以 `approval_denied` 终止，无输出文件，无重复写入；36.399s |
| H — 仅批准本次 | PASS | Desktop 批准一次，真实文件编辑产生预定义 37 字节文件及一条正确 artifact；40.528s |
| G/H — 审批幂等与范围 | PASS | 同一 device 的两个 execution 可各用原生 request ID；重放 200、冲突 409，文件状态不变 |
| I — 重启后的交互身份 | PASS（子项） | Node 单独重启，Task/Execution/Thread/Turn/Input 身份均保留；Desktop 仍显示待回答项 |
| I — 回答后的原生执行恢复 | FAIL | 重启后约 63s 内已回答，但原生 turn 未继续；180s watchdog 超时后取消，总计 181.070s |
| J — 冷启动 HTTP 重建 | PASS（手动加载） | Desktop/API 重启，凭据来自 encrypted-store；手动加载原 conversation，10 条历史消息和任务结果可恢复 |
| J — 新连接与连续序号 | PASS | 手动加载原会话后重连 RTC，真实回复追加为序号 11/12；最终原会话序号 1–12 唯一连续 |

I 的持久回答在 watchdog 前已经完成。受限原生事件计数只见 task_started、user_message、
function_call 各一条，未见 function_call_output；现有证据定位到原生续执行未完成，尚不足以断言
SDK 内部根因。没有通过新建任务或新 turn 替代原执行，也没有为碰运气追加调用。

J 冷启动先自动创建了一个空会话。操作者在 Desktop 的会话选项中手动输入原 conversation ID
并加载，再断开并重新连接语音。因此 J 证明 HTTP 持久化恢复和原会话可继续使用，
**不证明自动恢复最后选择的会话**。中间空会话的 RTC 已显式断开；B 记录的初始 RTC 未退役问题仍存在。

## Persistence Evidence

原 conversation：`01a075cd-058e-7d17-9bd8-affeeeaae2b0`。
执行设备：`01a075cc-feea-70bd-bc25-b38c4d8bbc50`。
最终保留 12 条原会话消息、7 个 task / 7 个 execution、2 个审批、2 个已回答 input、
11 条通知及 1 条 artifact。另有 J 自动创建的一个空会话；不能把它描述为恢复的原会话。

| 用途 | Jarvis task ID | 最终事实 |
| --- | --- | --- |
| C1 | `01a075d1-2fcf-707d-b385-59e1f4207cd4` | Succeeded，一个成功事件 |
| C2 | `01a075d2-6a32-7107-a777-4286d81aced5` | Succeeded，一个成功事件 |
| E | `01a075d3-46ba-7d2f-bb60-b6475a82f1c9` | Succeeded，只读结果匹配 |
| F | `01a075d4-0ba5-7083-b980-6ed3add4d9e1` | Succeeded，一次回答 |
| G | `01a075d5-73ba-7907-93e9-2bf501009c61` | Failed / approval_denied，无文件 |
| H | `01a075d6-9a97-7c33-ba29-9210a27f9e3b` | Succeeded，一次审批、一条 artifact |
| I | `01a075d8-0206-788b-87aa-bc1b6924963e` | Cancelled，之前恢复超时 |

H 的期望内容在任务创建前固定为测试值的 UTF-8 字节加一个 LF。实际文件 37 字节，
SHA-256 `aa9bfb27a3b60f1ce08216df68378794b81d40b402c77f2ead2253e52c2d8713`；
持久 artifact 的字节数、SHA 和允许路径均匹配，重放审批后 mtime/SHA 未变。
fixture 为 67 字节，SHA `b91a405403d7b7eb4bb0502d141fc6593b578e0fa0539fa7aac99e90b8f2390f`。

所有观察到的 outbox 均已发布，最大 Attempts 为 0；其中 notification.created 为 11，
notification.updated 为 22，task.userInputRequired / Answered 各 2，approval.required / resolved 各 2。
C 的预算以持久准入 ledger 的 2 次为准；空 sourceMessageIds 导致查询口径中的 delegationObserved 为 0，
该诊断计数不能代替真实调用次数。完整 execution/interaction ID、外部 ID 哈希及长度/SHA 见受限证据包。

## Security Result

**交付文件检查 PASS；全程交互安全不能标记 PASS。** 本轮前期 UI 工具的自动输出曾带出既有
OAuth 回跳凭据、私密文档内容及 fixture 预览。这些内容没有转存到报告、仓库或证据包；
此处不重现其值。文件扫描通过不能抹去先前工具输出的暴露事实。

最终证据在临时根删除前，对实际选用的 provider 凭据、本轮新 bearer、salt、测试值和设备凭据
完成扫描；后加的 cleanup-check 再经选用 provider 凭据及结构检查。报告及源码另经仓库 secret scan。
证据只包含白名单字段、内部 UUID、外部 ID 哈希、状态、计数、长度与 SHA。
无原始 prompt、transcript、provider DTO、JSONL、数据库或音频文件。目录为 0700，文件为 0600。
这些结论限于实际检查对象，不表示扫描了用户所有日常 Secrets。

清理已确认：本轮临时根及独立 Codex 登录文件已删除；两个唯一 launchd label、所属 API/Node/Desktop
及 watcher 进程均不存在；本轮专用 safeStorage Keychain 项删除后查询返回不存在。
自动化持久 UI 会话已重置。用户的日常数据库、登录 home、服务及未关联文件未被清理。

## Evidence

证据目录（被 Git 忽略）：
`artifacts/live/phase9b/e6823a71-5a51-459f-89b8-52bbeee12bc0/`。
包含 22 个受限 artifact JSON，加 `evidence.json` 与 `manifest.json`，合计 113608 字节。

- `evidence.json` SHA-256：`10294ecf7bd2a84d09528c74ac2693535259e327e4d41549237bcf7e9fb5da29`。
- `manifest.json` SHA-256：`b669e4cf165d71dc5be32d031fb7e4869b7630e0ed333b8a9d39063e34c7e48d`。
- `scenario-checks.json`：Desktop 操作、场景边界和 HTTP 核对。
- `session-check.json`、`pre-node-restart.json`、`pre-cold-start.json`：受限持久化前后快照。
- `realtime-track-check.json`、`watch-*.json`、`replay-*.json`、`conflict-*.json`：音轨、watchdog 和幂等结果。
- `cleanup-check.json`：所属资源清理后的缺失检查。

验证命令：

```sh
pnpm phase9b:validate-live-evidence artifacts/live/phase9b/e6823a71-5a51-459f-89b8-52bbeee12bc0
```

根代理与独立 reviewer 均验证了 schema、相对路径、全部字节数/SHA、候选身份与文件权限。
原始 DB 和原生日志仅用于本轮私有检查，未作为交付证据保留。

## Local Verification

除特别注明外，以下完整候选检查在 `daea6e6` 上执行，均 exit 0。

| 命令或检查 | 结果 |
| --- | --- |
| `dotnet restore Jarvis.sln --locked-mode`、`dotnet tool restore` | PASS |
| `dotnet ef migrations has-pending-model-changes --project src/backend/Jarvis.Infrastructure/Jarvis.Infrastructure.csproj --startup-project src/backend/Jarvis.Api/Jarvis.Api.csproj --context Jarvis.Infrastructure.Data.JarvisDbContext` | 无漂移 |
| `dotnet build Jarvis.sln --configuration Release --no-restore` | PASS |
| `dotnet test Jarvis.sln --configuration Release --no-build --no-restore` | 340/340，0 failed / skipped |
| `dotnet format Jarvis.sln --no-restore --verify-no-changes` | PASS |
| `dotnet list Jarvis.sln package --vulnerable --include-transitive` | 未报告漏洞 |
| `pnpm install --frozen-lockfile`、`pnpm typecheck`、`pnpm lint`、`pnpm build`、`pnpm check:package-audit` | PASS；执行于 `423e738`，其 workspace/frontend 与最终候选相同 |
| `pnpm test:headless` | 224 项全部通过；同上 workspace 身份 |
| `pnpm check:openapi` + 生成文件 `git diff --exit-code` | 字节一致 |
| `pnpm check:codex-schema`、`pnpm check:codex-schema-canonical`、`pnpm test:codex-schema-canonical` | PASS，canonical 测试 2/2 |
| `pnpm check:secrets`、`pnpm test:secret-scan` | PASS，fixture 1/1 |
| `pnpm test:service-manifest`、`pnpm test:ci-contract`、`pnpm test:phase9b-live-contract` | 分别 20/20、41/41、71/71 |
| `pnpm --filter @jarvis/desktop test:renderer-scenario:built` | PASS，7.76s |
| `bash tests/e2e/run-e2e.sh` | 八个命名场景 + 89 API + 51 Node 回归通过，37.3s |
| `bash eng/scripts/publish-macos-arm64.sh` | PASS，生成实际使用的自包含服务包 |
| `pnpm package:desktop:mac` | PASS，14 个包装测试，隔离安装及 encrypted-store 重启检查通过 |
| Electron 44 / Realtime SDK 0.17 实际 loopback TLS 准入检查 | 拒绝和约 2s 超时均 0 次出站；允许连接预留两个请求；302 目标收到 0 次请求 |

关键修复先在公开 API、实际 child process 或原生 JSONL 协议 seam 重现失败，再验证通过。
最终并发/取消定向检查覆盖 9 个 Node 与 27 个 API 用例；完整测试包含这些用例。
离线测试不会访问付费 provider，不能替代上表未通过的真实场景。

2026-09-07 的 CI 补充修复保留临时目录安全检查，仅让 preflight 测试使用私有临时父目录。
并发 JSONL 夹具改由 `/bin/sh` 读取临时脚本，避免 Linux 直接执行刚写入的脚本时触发
`Text file busy`。产品代码在 `Process.Start()` 失败时立即释放未启动的对象、清空字段并
原样抛出启动异常，防止后续 `DisposeAsync()` 的“未关联进程”覆盖原始原因；不吞掉退出等待异常。
Linux 完整 live contracts 已在带 init、可执行临时目录且禁用网络的容器中通过 71/71。
缺失可执行文件的公开 client 回归先在旧代码下复现清理异常覆盖，再验证保留
`Win32Exception` / `NativeErrorCode=2`。修复后 Device Node 测试在 macOS 与 Linux 各通过 78/78；
macOS 完整 live contracts 也通过 71/71。

## GitHub Actions

2026-09-07 用户明确要求继续推送后，正常具名分支推送成功，远端 SHA 与
`1f09342027eaf69c574393bfab97af1788bc09f1` 核对一致。此前审批模式为 Never 时的拒绝
已作为历史事实记录在该提交中，当前推送阻断已解除。

PR #8 于 2026-09-07 开为草稿，后于 2026-09-28 合入 `main`。该 PR 的完整矩阵记录见 [PR #8 checks](https://github.com/HoboCY/Jarvis/pull/8/checks)。
最终 head、run URL、十个 job 和七份 artifact 的核对结果在 PR 描述与交付回复中记录，
不能用旧 run 或本地测试代替。live 证据仍绑定实际安装的 `daea6e6`，后续文档提交不改写该身份。

首轮 [Run #32](https://github.com/HoboCY/Jarvis/actions/runs/34078922161) 对应
`275c69d804e55c6d87595131dbad1db130d556ed`，因上述临时目录及进程启动失败路径未通过。
workspace、Desktop renderer、mobile-static、Android 和 iOS 原生检查成功；E2E 与 macOS
因前置失败被跳过，summary 随之失败。该 run 不计为最终远端通过证据。

## Review

独立 reviewer 复核最终代码，没有未关闭的 P1/P2 代码发现；数据库 Down 的限制已在本报告明确。
独立 evidence review 验证了 22 个 artifact、manifest、权限及场景分级，没有交付证据阻塞项。
review 明确保留 B/C 缺口、I 原生恢复失败、J 手动加载范围及交互安全暴露，未将其判为验收通过。
D 的 453ms 取自 I 的相同取消窗口，没有声称完成独立 D 或 provider 取消实验。

## Residual UNVERIFIED

仅列阶段外事项：真人声学与听感、实体手机音频、生产设备身份与 Keychain 部署、签名公证、
生产安装和组织级发布治理。阶段内 B/C/I 以及退出 session 生命周期问题已列于场景结果，
不得被归入这些阶段外事项。Phase 9A 摘要归档内容的 HTTP 403 限制见基线部分。

## Commits

| 代码提交 | 范围 |
| --- | --- |
| `e4d8e2db37eb7e48eb6ef0e87f241f1158da283a` | 隔离 Desktop live profile |
| `0fc78a07fc6d39a3d5ed71a227243832e482ec1c` | Node 配对后保留默认 Desktop |
| `070b5cca673020ea5e9ec931882fb936abaf378a` | App Server 命令只绑定一次 |
| `f90946285bfff6e08635239fa6712b4a0cc608ed` | 调用前预算、真实 completion、音轨和证据 seam |
| `423e738df09a26b43643478a61f4f799077a6eff` | Desktop 子进程保留预算控制环境变量 |
| `daea6e626592cab238c579c31fa65e914215e354` | 持久取消、迭代器并发、续租冲突及审批执行范围 |

`9c993668aa354da3d93e93cad764b8c2782a7873` 记录验收报告与回滚计划；其父代码候选就是本次真实运行 SHA。
`1f09342027eaf69c574393bfab97af1788bc09f1` 记录当时的远端策略阻断；以上提交已于
2026-09-07 推送。后续 CI 修复与交付文档提交由 PR commit 列表标识，最终 head 见交付回复。

## Next

Complete the unresolved Phase 9B live gate before Phase 9C.
