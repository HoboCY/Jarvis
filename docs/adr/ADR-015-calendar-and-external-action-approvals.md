# ADR-015：Outlook/Google 日历接入与外部动作审批闭环

- 状态：已接受并落地（演进 [ADR-011](./ADR-011-maf-agent-harness-and-tool-plugins.md)）
- 决策：
  1. **独立的外部动作审批队列（`ExternalActionProposal`）**：
     - 保持 Codex 设备侧 `Approval` 实体与 Phase 4/9B 租约/审批语义不变，新增 `ExternalActionProposals` 表与 `ExternalActionService` 专门治理邮箱写入（`email.archive`、`email.mark_read`、`email.move_folder`、`email.apply_label`、`email.create_draft_reply`）与日历创建（`calendar.create_event`）。
     - 通过 `CreatedByTurnKey` 强制执行**跨轮次保护**：同一 Agent 轮次内生成的提案不允许在同轮次自动批准，必须由用户在后续会话确认或在桌面端/API 点击「批准执行」。
     - 创建提案时在同一事务内写入 `action.proposed` 通知及 `notification.created` Outbox 事件，确保客户端实时感知。
  2. **真实邮箱执行与统一日历插件（`CalendarToolsPlugin` + `ActionToolsPlugin`）**：
     - 为 `OutlookGraphEmailClient` 与 `GmailApiEmailClient` 实现 `ExecuteActionAsync`，支持归档、标为已读、移动文件夹/打标签以及保存回复草稿（严禁自动发送）。
     - 复用现有 OAuth2 PKCE 与 `OAuthAccessTokenCache` 基建，在默认 Scope 中增量加入 `Calendars.ReadWrite`（Outlook）与 `calendar.events`（Google），并在缺失日历 Scope 时给出清晰的重新授权提示（不破坏旧连接）。
     - 新增 `list_calendar_events`、`find_free_slots`（自动合并跨日历忙闲区间）、`propose_calendar_event` 及 `list_pending_actions` / `approve_pending_action` / `reject_pending_action`。
- 影响：
  - 新增 EF Core 迁移 `AddExternalActionProposals` 与端点 `/api/v1/actions`、`/api/v1/calendar/events`。
  - 桌面端 `#approval-panel` 同步展示待确认的外部动作提案并支持一键批准执行或拒绝。
