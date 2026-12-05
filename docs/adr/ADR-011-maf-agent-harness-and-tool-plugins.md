# ADR-011：后端采用 Microsoft Agent Framework + Harness 与 Tool Plugin 架构

- 状态：已接受并落地（演进 [ADR-009](./ADR-009-no-generic-repository-heavy-agent-framework.md)）
- 后续演进见 [ADR-012 语音和文字共用后端 Agent](./ADR-012-backend-agent-voice-turns.md)。
- 决策：
  1. 后端文本 Agent 主脑采用 **Microsoft Agent Framework**（`Microsoft.Agents.AI 1.28.0` + `Microsoft.Extensions.AI 10.11.1` + `Microsoft.Extensions.AI.OpenAI 10.11.1` + `OpenAI 2.14.0`）配合显式 **Harness 中间件层（`JarvisAgentHarness`）** 驱动对话与多步工具调用；Harness 统一治理单轮工具调用上限（8 次）、超时控制、错误收敛与结构化日志（`[LoggerMessage]`）。
  2. 保持 Clean Architecture 单向依赖边界：`Jarvis.Domain` 维持零外部依赖（新增 `EmailConnection` 与 `Message.CreateAssistantTextMessage`），`Jarvis.Application` 只定义框架无关端口（`ITextAgentRuntime`、`ITextAgentStore`、`IEmailProviderClient`、`IEmailConnectionStore`、`IEmailOAuthService`、`IEmailTokenProtector`）与核心用例，所有 MAF / MEAI 适配、Harness 管道与 `AIFunction` Tool 插件封装在 `Jarvis.Infrastructure` 中。
  3. 桌面端与移动端脱离对前端 Realtime WebRTC 语音会话的强依赖，默认通过后端纯文本 Agent 入口（`POST /api/v1/conversations/{conversationId}/turns/text`、`GET /api/v1/conversations`）完成对话、任务委派与结果回报；语音保留为可选通道。
  4. 外部系统能力以 **Tool Plugin（`IAgentToolPlugin` 输出 MAF `AITool`）** 形式注册到 Harness，首批落地：
     - `TaskToolsPlugin`：`delegate_task`、`get_task_status`、`cancel_task`
     - `MemoryToolsPlugin`：`remember_fact`
     - `EmailTriageToolPlugin`：`list_email_accounts`、`list_emails`、`read_email`、`propose_email_action`、`get_email_monitor_status`、`configure_email_monitor`（支持 Outlook / Microsoft Graph 与 Gmail REST API；读操作与高风险写操作严格分离，写操作默认仅输出待确认提案，不静默修改用户邮箱）。
  5. 邮箱接入采用 **公共 OAuth 端点预置 + 应用级 ClientId 一次配置 + 用户自助 OAuth2 PKCE 登录**：
     - 微软 Entra / Graph 与 Google OAuth / Gmail 的公共端点与只读 Scope 预置在 `appsettings.json` 与 `EmailOptions`；
     - 新增 `EmailConnections` 数据表（按 `(UserId, Provider)` 唯一索引），Refresh Token 经 ASP.NET Core Data Protection（用途 `Jarvis.EmailConnections.RefreshToken.v1`）加密存储；
     - 新增 `GET /api/v1/email/accounts`、`POST /api/v1/email/oauth/{provider}/start`、`GET /api/v1/email/oauth/{provider}/callback`（匿名、由一次性 PKCE state 防护）、`DELETE /api/v1/email/accounts/{provider}`；
     - OAuth 回调校验必需的邮件读取 Scope（`Mail.Read` / `gmail.readonly`），成功后通过 SignalR `ClientHub` 推送 `email.connectionUpdated` 自动唤起并刷新桌面端，同时回调页提供 `jarvis://email-connected` 深链回跳移动端。
- 原因：
  - Phase 0–9 阶段已验证控制面状态机、租约、幂等、审批和 Device Node 边界；进入面向真实任务（首批为 Outlook + Gmail 邮件整理）的实用 Agent 阶段后，需要标准化、多步可组合的工具调用、中间件治理与可插拔工具生态；
  - 将 MAF 隔离在 `Jarvis.Infrastructure` 的 Harness 之后，既获得官方 `ChatClientAgent` / `IChatClient` / `AIFunction` 能力，又确保领域模型与数据库事实状态不被框架黑盒接管；
  - 桌面端与移动端提供内置「邮箱接入」入口，用户无需手工维护邮箱凭据文件，也无需暴露任何标准 API Key 或 OAuth 密钥到前端。
- 影响：
  - `Directory.Packages.props` 新增并锁定 `Microsoft.Agents.AI`、`Microsoft.Extensions.AI`、`Microsoft.Extensions.AI.OpenAI` 与 `OpenAI`；
  - 新增 EF Core 迁移 `AddEmailConnections` 与 OpenAPI 契约同步（`artifacts/openapi/openapi.json`、`packages/contracts-ts/src/generated/openapi.ts`）；
  - 桌面端升级为默认纯文本 MAF Agent 对话体验：发送后立即显示乐观用户消息与「思考中」气泡，助手消息采用零依赖、防 XSS 的纯 React Markdown 渲染器（`MarkdownMessage`），右侧控制面板提供「邮箱接入（Outlook / Gmail）」与增强任务终态展示；
  - 移动端同步支持纯文本 Agent 对话与「邮箱接入（Outlook / Gmail）」浏览器授权入口。
