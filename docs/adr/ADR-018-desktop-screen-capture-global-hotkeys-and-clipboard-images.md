# ADR-018: Desktop Screen Capture, Global Hotkeys & Smart Clipboard Images

- **Status**: Accepted
- **Date**: 2026-12-08

## Context
Batch 4 (ADR-017) enabled multimodal image/document attachments and text clipboard pasting inside Jarvis. However, daily desktop workflows still required manually taking screenshots via OS tools, switching windows back to Jarvis, and pasting or selecting files by hand.

## Decision
1. **Desktop Screen & Window Capture (`desktop-capture.ts`, `main.ts`)**:
   - Use Electron `desktopCapturer` in the main process (checking macOS `systemPreferences.getMediaAccessStatus("screen")`) to capture either the active cursor display (briefly hiding the Jarvis window for 180ms when capturing full screen) or a user-selected screen/window from an in-app picker modal.
   - Normalize captured images to at most 1920px on the longest side and <= 8 MB PNG, reusing the existing `/api/v1/attachments` upload pipeline.
2. **Global Hotkeys (`desktop-shortcuts.ts`, `desktop-shortcut-store.ts`)**:
   - Register three customizable system-wide accelerators via Electron `globalShortcut`:
     - Show/Hide Jarvis & focus composer (`CommandOrControl+Shift+Space`)
     - Quick Screen Capture & Attach (`CommandOrControl+Shift+A`)
     - Quick Paste Clipboard & Focus (`CommandOrControl+Shift+V`)
   - Persist shortcut configuration atomically in `<userData>/desktop/desktop-shortcuts.json` (`0o600`, symlink-safe) and expose registration status + macOS Screen Recording settings shortcut in `SettingsView`.
3. **Smart Clipboard Image/Text Paste & Drag-and-Drop**:
   - Upgrade `desktop:readClipboardPayload` to read `clipboard.readImage()` first (PNG data URL, bounded to 1920px / 8 MB) and fall back to `clipboard.readText()`.
   - Support drag-and-drop onto the composer dock, inline 36x36 image thumbnail previews (`img-src 'self' data: blob:;` in renderer CSP), and attachment-only sends with a default analysis prompt.

## Consequences
- No backend schema or API changes were needed; all captures and clipboard images flow through the audited `/api/v1/attachments` endpoint.
- Renderer CSP remains locked down against remote `https:` image origins while permitting local `data:` / `blob:` previews.
