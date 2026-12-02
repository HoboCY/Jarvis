# Phase 11 实施与验证报告：重要邮件定时巡检与通知推送

- 日期：2026-12-02
- 分支：`feat/email-monitor-notifications`（基于 `main` @ `f545b0b`）

## 1. 目标与设计原则

在 Phase 10 已完成 Outlook + Gmail OAuth 接入和 MAF Agent 邮件整理的基础上，本阶段实现「后台无人值守定时巡检重要未读邮件，并通过现有持久通知与 Outbox/SignalR 通道主动推送给桌面端和移动端」：

1. **复用既有可靠通知管线**：不另造通知表，统一写入 `Notifications`（`type = "email.important"`，支持 `acknowledge`）+ `OutboxMessages("notification.created")` → `OutboxDispatcher` → SignalR `ClientHub`；
2. **双重防重与防打扰**：`EmailMonitorSeenMessages` 按 `(UserId, Provider, ExternalMessageId)` 过滤已判定邮件，配合 `Notification(UserId, DedupKey)` 唯一索引确保永不重复弹窗；默认仅回溯最近 24 小时未读且每轮最多推送 5 条；
3. **规则 + AI 混合分类与优雅降级**：VIP 发件人与自定义关键词规则优先；开启 AI 识别时调用已配置的 DeepSeek/OpenAI `IChatClient` 批量打标，LLM 不可用时自动回退规则引擎，不中断巡检。

## 2. 改动文件清单

- **Domain**：
  - `src/backend/Jarvis.Domain/Email/EmailMonitorSetting.cs`（新增）
  - `src/backend/Jarvis.Domain/Email/EmailMonitorSeenMessage.cs`（新增）
  - `src/backend/Jarvis.Domain/Notifications/Notification.cs`（`email.important` 支持 `acknowledge`）
- **Contracts & Application**：
  - `src/backend/Jarvis.Contracts/EmailMonitorContracts.cs`（新增）
  - `src/backend/Jarvis.Application/Email/EmailMonitorPorts.cs`（新增）
  - `src/backend/Jarvis.Application/Email/EmailMonitorService.cs`（新增）
- **Infrastructure & Migrations**：
  - `src/backend/Jarvis.Infrastructure/Data/JarvisDbContext.cs` 与迁移 `AddEmailMonitoring`
  - `src/backend/Jarvis.Infrastructure/Email/EfEmailMonitorStore.cs`（新增）
  - `src/backend/Jarvis.Infrastructure/Email/LlmEmailImportanceClassifier.cs`（新增）
  - `src/backend/Jarvis.Infrastructure/Email/EmailMonitorHostedService.cs`（新增）
  - `src/backend/Jarvis.Infrastructure/InfrastructureServiceCollectionExtensions.cs`
  - `src/backend/Jarvis.Infrastructure/Email/GmailApiEmailClient.cs`、`OutlookGraphEmailClient.cs`、`OAuthAccessTokenCache.cs`（刷新 OAuth token 时自动 `.Trim()` 凭据与地址并记录脱敏失败状态码日志）
  - `src/backend/Jarvis.Infrastructure/Agent/Plugins/EmailTriageToolPlugin.cs`（新增 `get_email_monitor_status`、`configure_email_monitor`）
- **API & OpenAPI**：
  - `src/backend/Jarvis.Api/Email/EmailEndpoints.cs`（`GET/PUT /api/v1/email/monitor`、`POST /api/v1/email/monitor/run-now`）
  - `src/backend/Jarvis.Api/Program.cs`、`appsettings.json`
  - `artifacts/openapi/openapi.json`、`packages/contracts-ts/src/generated/openapi.ts`
- **Desktop & Mobile**：
  - `src/clients/desktop/src/main/main.ts`、`src/preload/index.ts`、`src/renderer/global.d.ts`、`src/renderer/App.tsx`、`src/renderer/app.css`、`scripts/renderer-scenario.mjs`
  - `src/clients/mobile/src/session/MobileApiSession.ts`、`src/clients/mobile/App.tsx`
- **Tests & Docs**：
  - `tests/backend/Jarvis.Application.Tests/EmailMonitorServiceTests.cs`
  - `tests/backend/Jarvis.Api.IntegrationTests/EmailMonitorApiTests.cs`
  - `tests/backend/Jarvis.Api.IntegrationTests/TestApplicationFactory.cs`
  - `tests/backend/Jarvis.Infrastructure.Tests/EmailConnectorTests.cs`（`EmailClientsTrimWhitespaceInOAuthRefreshCredentials` 回归测试）
  - `docs/adr/ADR-011-maf-agent-harness-and-tool-plugins.md`、`docs/clients/mobile.md`、`docs/jarvis_v1_architecture_and_codex_execution_spec.md`

## 3. 验证命令与结果

- `dotnet test Jarvis.sln --configuration Release --no-restore`：**404 / 404 通过**（Architecture 4、Domain 26、Application 21、Infrastructure 64、DeviceNode 105、Api.Integration 176、E2E 8，0 警告 0 错误）
- `dotnet ef migrations has-pending-model-changes`：通过（无未生成迁移）
- `pnpm check:openapi`：通过（`openapi.json` 与 `openapi.ts` 字节级一致）
- `pnpm build && pnpm typecheck && pnpm lint`：通过
- `pnpm test:headless`：通过（contracts-ts 7/7、realtime-agent 13/13、api-client-ts 4/4、Desktop 单元测试 247/247、wake-word 17/17、package 14/14）
- `pnpm --filter @jarvis/desktop test:renderer-scenario:built`：通过（`stderrClean: true`，`consoleErrors: []`）
- `pnpm --filter @jarvis/mobile test`：**52 / 52 通过**
- `pnpm check:mobile-native-config && pnpm check:secrets && pnpm test:secret-scan && pnpm test:ci-contract`：通过（secret-scan 1/1、ci-contract 43/43）
