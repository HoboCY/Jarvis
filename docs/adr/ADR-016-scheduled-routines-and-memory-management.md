# ADR-016：定时简报（Scheduled Routines）与长期记忆管理

- 状态：已接受并落地（演进 [ADR-011](./ADR-011-maf-agent-harness-and-tool-plugins.md)）
- 决策：
  1. **通用定时例程引擎（`ScheduledRoutine` + `RoutineHostedService`）**：
     - 新增 `ScheduledRoutines` 表与 `RoutineScheduleCalculator`（支持 `daily`、`weekdays`、`weekly`、`intervalMinutes`，默认 `Asia/Shanghai` 时区）。
     - 支持两种动作类型：`dailyBriefing`（自动聚合今日日程、待办提醒、未读重要邮件与待审批外部操作，且严格不将未读邮件标为已读）与 `agentPrompt`（通过 `ITextAgentRuntime` 运行定时指令）。
     - 每次执行通过 `EfRoutineStore.RecordRunWithNotificationAsync` 在单事务内更新运行记录并发送 `routine.completed` 通知与 `notification.created` Outbox 事件。
  2. **长期记忆可查可忘（`list_memories` / `search_memory` / `forget_fact`）**：
     - 在现有 `MemoryService` 基础上新增 `ListActiveAsync` 检索与 `GET /api/v1/memory-facts?query=...` 端点。
     - `MemoryToolsPlugin` 补齐 `list_memories`、`search_memory` 与 `forget_fact`（支持按 UUID 或键名撤销记忆），桌面端设置中心新增「定时简报」与「长期记忆」标签页。
- 影响：
  - 新增 EF Core 迁移 `AddScheduledRoutines` 与管理端点 `/api/v1/routines`。
  - 同步更新 OpenAPI、TypeScript 契约与桌面端设置界面。
