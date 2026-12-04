# Jarvis intelligent assistant control panel

This document records the UI architecture and prototype-driven implementation for the Electron desktop renderer (`src/clients/desktop/src/renderer`).

## UI library & design paradigm

- **Component & Icon System**: Built with **Ant Design 6 (`antd`)**, **Ant Design X (`@ant-design/x`)**, and **`lucide-react`**, bundled statically by esbuild into `dist/renderer/main.js` and `dist/renderer/main.css` with strict CSP compliance.
- **Resident Agent Command Deck (Non-Chat Paradigm)**: Designed for a personal always-on resident agent rather than a multi-thread messenger app—eliminating chat history sidebars and messenger bubbles in favor of:
  1. **`72px` Left Vertical Rail**: Monogram badge, 5 core sections (`中枢`, `记录`, `任务`, `审批`, `设置`), quick Dark/Light theme toggle, and online presence avatar.
  2. **Center Command & Briefing Stage**: Single-line Top HUD bar (`Jarvis · 常驻运行中`, inline horizontal voice waveform capsule, notifications, Realtime controls, context menu) + chronological full-width Command Prompt Entries (`>`) and Structured Intelligence Briefing Cards + bottom floating Command Bar.
  3. **Right Live Operations Panel (`行动中心`)**: Pending Approvals (coral left accent), Running Tasks (glowing indigo progress bar & user-input form), Proactive Notifications, Terminal Tasks, Artifacts, and compact System/Pairing status.
  4. **Dedicated Settings Center (`设置`)**: 2-column Ant Design 6 settings view (`邮箱与巡检`, `工作区与权限`, `外观与主题`, `语音与上下文`, `系统诊断与配对`).
- **Light / Dark / System Theme**: Defaults to Light theme (`#F4F6FA`, `#ECEFF5`, `#FFFFFF`, `#3B66F5`) with instant Light / Dark / System switching persisted in `localStorage`.
