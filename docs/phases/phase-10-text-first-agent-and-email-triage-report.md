# Phase 10 实施与验证报告：Text-First MAF Agent、Harness 与 Outlook / Gmail 邮件整理

- 日期：2026-12-02
- 分支：`feat/text-first-agent`（基于 `main` @ `cdf12e3`）
- 关联架构决策：[ADR-011](../adr/ADR-011-maf-agent-harness-and-tool-plugins.md)（演进 [ADR-009](../adr/ADR-009-no-generic-repository-heavy-agent-framework.md)）

## 1. 背景与目标

在 Phase 0–9B 已验证控制面状态机、幂等、审批、Device Node 与桌面/移动端链路的基础上，本阶段优先转向「不依赖语音即可完成真实任务」的实用 Agent 目标，并以 **Outlook + Gmail 跨邮箱邮件整理** 作为首批真实场景落地：

1. 后端以 **Microsoft Agent Framework（MAF）+ Harness + Tool Plugin** 作为纯文本 Agent 主脑；
2. 桌面端与移动端默认支持脱离 Realtime 语音直接对话，并内置自助式 **「邮箱接入（Outlook / Gmail）」** 入口；
3. 预置微软 Entra / Graph 与 Google OAuth / Gmail 公共配置，应用级 `ClientId` 仅需后端配置一次，个人邮箱 Refresh Token 在后端加密持久化；
4. 实机端到端打通 Outlook 与 Gmail 真实拉信整理，并补齐交互体验（乐观上屏、思考中气泡、安全 Markdown 渲染、OAuth 授权完成后自动切回桌面端）。

## 2. 改动文件清单

### 2.1 架构与文档
- `docs/adr/ADR-011-maf-agent-harness-and-tool-plugins.md`（新增）
- `docs/adr/ADR-009-no-generic-repository-heavy-agent-framework.md`（补充由 ADR-011 演进说明）
- `docs/jarvis_v1_architecture_and_codex_execution_spec.md`（同步 §26 ADR 基线、§28 扩展点状态与 §31 Phase 10 演进记录）
- `docs/clients/mobile.md`（补充 Text-First Agent 对话与 Outlook/Gmail 自助接入说明）
- `docs/phases/phase-10-text-first-agent-and-email-triage-report.md`（本报告）

### 2.2 后端依赖、领域模型与数据库迁移
- `Directory.Packages.props`、`src/backend/Jarvis.Infrastructure/Jarvis.Infrastructure.csproj` 及各项目 `packages.lock.json`：
  - 新增锁定 `Microsoft.Agents.AI` `1.28.0`、`Microsoft.Extensions.AI` `10.11.1`、`Microsoft.Extensions.AI.OpenAI` `10.11.1`、`OpenAI` `2.14.0`。
- `src/backend/Jarvis.Domain/Conversations/Message.cs`：新增 `Message.CreateAssistantTextMessage(...)`。
- `src/backend/Jarvis.Domain/Email/EmailConnection.cs`：新增 `EmailProvider`、`EmailConnectionStatus`、`EmailConnection`。
- `src/backend/Jarvis.Infrastructure/Data/JarvisDbContext.cs` 与迁移 `20261202000646_AddEmailConnections`：新增 `EmailConnections` 表及 `(UserId, Provider)` 唯一索引。

### 2.3 Contracts、Application 与 Infrastructure（MAF Harness + Tool Plugins + Email OAuth）
- `src/backend/Jarvis.Contracts/ConversationContracts.cs`、`EmailContracts.cs`
- `src/backend/Jarvis.Application/Conversations/TextAgentService.cs`、`IConversationStore.cs`、`ConversationService.cs`
- `src/backend/Jarvis.Application/Email/EmailPorts.cs`、`EmailConnectionPorts.cs`、`EmailToolService.cs`
- `src/backend/Jarvis.Infrastructure/Agent/IAgentToolPlugin.cs`、`ConfiguredChatClientFactory.cs`、`JarvisAgentHarness.cs`
- `src/backend/Jarvis.Infrastructure/Agent/Plugins/TaskToolsPlugin.cs`、`MemoryToolsPlugin.cs`、`EmailTriageToolPlugin.cs`
- `src/backend/Jarvis.Infrastructure/Conversations/EfConversationStore.cs`、`EfTextAgentStore.cs`
- `src/backend/Jarvis.Infrastructure/Email/EmailOptions.cs`、`OAuthAccessTokenCache.cs`、`EfEmailConnectionStore.cs`、`EmailOAuthService.cs`、`OutlookGraphEmailClient.cs`、`GmailApiEmailClient.cs`
- `src/backend/Jarvis.Infrastructure/InfrastructureServiceCollectionExtensions.cs`

### 2.4 API 与 OpenAPI 契约
- `src/backend/Jarvis.Api/Conversations/ConversationEndpoints.cs`：新增 `GET /api/v1/conversations`、`POST /api/v1/conversations/{conversationId:guid}/turns/text`。
- `src/backend/Jarvis.Api/Email/EmailEndpoints.cs`、`DataProtectionEmailTokenProtector.cs`：新增 `GET /api/v1/email/accounts`、`POST /api/v1/email/oauth/{provider}/start`、`GET /api/v1/email/oauth/{provider}/callback`（校验一次性 PKCE state 与邮件读取 Scope，成功后推送 SignalR `email.connectionUpdated` 并输出 `jarvis://email-connected` 回跳页）、`DELETE /api/v1/email/accounts/{provider}`。
- `src/backend/Jarvis.Api/Program.cs`、`Outbox/SignalRNotificationPublisher.cs`、`appsettings.json`
- `artifacts/openapi/openapi.json`、`packages/contracts-ts/src/generated/openapi.ts`

### 2.5 桌面端与移动端
- Desktop：
  - `src/clients/desktop/src/main/main.ts`、`src/preload/index.ts`、`src/renderer/global.d.ts`：新增纯文本轮次、会话列表、工作目录选择、邮箱接入 IPC；监听 `email.connectionUpdated` 自动唤起并聚焦桌面端窗口；主窗口增加 `did-fail-load` 自动重试恢复。
  - `src/clients/desktop/src/renderer/App.tsx`、`app.css`、`realtime-connect-flow.ts`、`task-feed.ts`：默认脱离语音走后端 MAF Agent；发送消息后乐观上屏 + 思考中脉冲气泡；右侧控制面板新增「邮箱接入（Outlook / Gmail）」与历史会话切换；终态任务展示目标与摘要。
  - `src/clients/desktop/src/renderer/MarkdownMessage.tsx`、`markdown-message.test.ts`：零依赖、无 `dangerouslySetInnerHTML` 的纯 React Markdown 渲染组件（标题、加粗/斜体/删除线、行内/块级代码、列表与待办复选框、引用、表格、安全链接）。
- Mobile：
  - `src/clients/mobile/src/session/MobileApiSession.ts`、`src/clients/mobile/App.tsx`：新增 `deleteJson`、纯文本 Agent 发送与「邮箱接入（Outlook / Gmail）」浏览器授权入口（回前台自动刷新）。

### 2.6 自动化测试
- `tests/backend/Jarvis.Infrastructure.Tests/EmailConnectorTests.cs`
- `tests/backend/Jarvis.Api.IntegrationTests/TextAgentApiTests.cs`、`EmailOAuthApiTests.cs`、`TestApplicationFactory.cs`
- `src/clients/desktop/src/renderer/realtime.test.ts`、`markdown-message.test.ts`

## 3. 本地 OAuth 应用配置说明（不提交密钥）

微软 Entra / Graph 与 Google OAuth / Gmail 的公共端点与只读 Scope 已预置在 `src/backend/Jarvis.Api/appsettings.json`。本地或个人部署仅需往 `Jarvis.Api` User Secrets 写入应用级 OAuth Client 信息一次：

```bash
# Outlook（公共客户端 PKCE，回调 http://127.0.0.1:5004/api/v1/email/oauth/outlook/callback）
dotnet user-secrets set "Email:Outlook:ClientId" "<Outlook_ClientId>" --project src/backend/Jarvis.Api/Jarvis.Api.csproj

# Gmail（Web 应用，回调 http://127.0.0.1:5004/api/v1/email/oauth/gmail/callback）
dotnet user-secrets set "Email:Gmail:ClientId" "<Gmail_ClientId>" --project src/backend/Jarvis.Api/Jarvis.Api.csproj
dotnet user-secrets set "Email:Gmail:ClientSecret" "<Gmail_ClientSecret>" --project src/backend/Jarvis.Api/Jarvis.Api.csproj
```

## 4. 验证命令与结果

### 4.1 后端、OpenAPI 与数据迁移
| 检查项 | 命令 | 结果 |
|---|---|---|
| 全量 .NET Release 测试 | `dotnet test Jarvis.sln --configuration Release --no-restore` | **400 / 400 通过**（Architecture 4、Domain 26、Application 19、Infrastructure 63、DeviceNode 105、Api.Integration 175、E2E 8） |
| OpenAPI 契约一致性 | `pnpm check:openapi` | 通过（`openapi.json` 与 `openapi.ts` 字节级一致） |
| EF Core 模型与迁移检查 | `dotnet ef migrations has-pending-model-changes ...` | 通过（无未生成迁移） |

### 4.2 前端、桌面端、移动端与安全门禁
| 检查项 | 命令 | 结果 |
|---|---|---|
| Workspace 构建 | `pnpm build` | 通过 |
| TypeScript 类型检查 | `pnpm typecheck` | 通过 |
| ESLint 检查 | `pnpm lint` | 通过 |
| 桌面端无头测试（单测 + 唤醒词 + 打包） | `pnpm test:headless` | 通过（Desktop 单元测试 247/247，含 Markdown 与纯文本发送测试） |
| 移动端单元测试 | `pnpm --filter @jarvis/mobile test` | 通过（52 / 52） |
| 移动端原生配置门禁 | `pnpm check:mobile-native-config` | 通过 |
| 密钥与泄露扫描 | `pnpm check:secrets && pnpm test:secret-scan` | 通过 |

### 4.3 实机端到端验证（真实服务，非 Mock）
- 在本机 macOS 启动 `Jarvis.Api`（`http://127.0.0.1:5004`）与 `Jarvis Desktop`；
- 真实完成 **Outlook（Microsoft Graph）** 与 **Gmail（Google Gmail API）** 浏览器 OAuth2 PKCE 授权，验证 Refresh Token 经 Data Protection 加密入库、后端重启后自动保持已连接；
- 真实通过桌面端发送邮件整理指令，验证后端 **MAF `JarvisAgentHarness` + DeepSeek** 多步调用 `list_email_accounts` / `list_emails` / `read_email` / `propose_email_action` 拉取真实邮件并输出排版良好的 Markdown 整理结果。

## 5. 已知风险与未决事项

1. **邮箱写操作尚未执行真实回写**：当前 `EmailTriageToolPlugin` 严格限定为只读拉取 + `propose_email_action` 输出待确认提案；真正执行标已读、归档、建草稿等写操作将在后续阶段接入显式 `ApprovalKind.ExternalWrite` 审批闭环并按需申请 `Mail.ReadWrite` / `gmail.modify` 权限。
2. **本机 Node 版本偏差**：本机运行环境为 Node `25.0.0`（仓库与 CI 锁定 Node `24.19.0`），以 GitHub Actions PR CI（Node 24.19.0 + Android/iOS 原生编译门禁）作为最终跨平台验证依据。
3. **开发态未签名 Electron 钥匙串弹窗**：本地以未签名开发态运行 Electron 时，`safeStorage` 可能触发 macOS Keychain 弹窗阻塞；主窗口已添加 `did-fail-load` 重试保护，开发态调试也可附带 `--use-mock-keychain` 跳过系统弹窗。
4. **既有 NuGet 警告**：仓库原有的 `Microsoft.AspNetCore.SignalR.Common 10.0.11` 仍报 `NU1903`（`GHSA-334f-vvp4-7g6p`），与本阶段新增依赖无关。

## 6. 下一阶段前置条件与方向

- 接入 `ApprovalKind.ExternalWrite` 邮件写操作审批执行（归档 / 标已读 / 创建回复草稿，默认逐条或批量经用户确认后执行）；
- 可选增加后台定时巡检未读重要邮件并经现有 `Outbox + SignalR Notification` 主动推送提醒；
- 视需要扩展更多 `IAgentToolPlugin`（如日历、待办、本地项目工作流）复用同一套 MAF Harness 治理管道。
