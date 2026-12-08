# ADR-020: Action Approval Preview, Scheduled Skill Routines, Mobile Parity & Voice-Desktop Synergy

- **Status**: Accepted
- **Date**: 2026-12-08

## Context
With core P0–P2 tools, desktop capture/hotkeys (ADR-018), and self-extending skills (ADR-019) in place, four practical gaps remained for daily use:
1. Approving `script.run` / `skill.run` / `mcp.install_server` lacked payload/code inspection and one-click skill trust promotion.
2. Scheduled routines required LLM prompts even for deterministic scripts.
3. Mobile lacked panels for pending external actions, scheduled routines, reminders, and attachment forwarding.
4. Voice turns could not automatically attach the active screen on explicit screen-inspection requests or promote skill trust via voice confirmation.

## Decision
1. **Approval Payload Preview & Trust Promotion**:
   - Expose `PayloadJson` on `ExternalActionResponse` and optional `TrustSkill` on `ApproveExternalActionRequest` / `ActionToolsPlugin.approve_pending_action` / `ExternalActionService.ApproveAndExecuteAsync`.
   - Desktop and Mobile render expandable script/JSON previews on pending external actions plus a one-click "批准并信任" action for `skill.run` proposals.
2. **Zero-Token Scheduled Skill Routines & Templates**:
   - Add `RoutineActionKind.Skill`, `SkillId`, and `SkillArgumentsJson` to `ScheduledRoutine` (`AddSkillRoutines` EF migration).
   - `RoutineService` validates that scheduled skills exist, are executable, and are already `TrustedAutoRun`, then executes them directly via `SkillService.RunDirectAsync` without calling an LLM.
   - Surface 4 starter skill templates (`git-standup`, `folder-audit`, `http-health-check`, `log-error-digest`) in Desktop Settings.
3. **Mobile Feature Parity (`src/clients/mobile`)**:
   - Add `MobileWorkspacePanelsClient` (`MobileWorkspacePanels.ts`) for pending external actions, routines (with `run-now`), reminders (`complete`/`dismiss`), and attachment uploads; extend `MobileConversationController` with `attachmentIds` support.
4. **Voice-Desktop Screen Synergy (`voice-screen-intent.ts`)**:
   - Detect explicit screen-inspection voice phrases in `shouldAutoAttachScreenForVoice` (gated by `voiceAutoScreen` setting, default enabled) and automatically capture + attach the current screen when submitting a Desktop voice turn.

## Consequences
- Users can safely inspect and promote agent-authored scripts, run deterministic skills on a schedule at zero token cost, manage approvals/routines/reminders from Mobile, and ask voice questions about what is on their screen.
