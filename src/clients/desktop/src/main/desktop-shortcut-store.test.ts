import { strict as assert } from "node:assert";
import { mkdtemp, readFile, rm, stat } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { DEFAULT_SHORTCUT_CONFIG } from "./desktop-shortcuts.js";
import { DesktopShortcutStore } from "./desktop-shortcut-store.js";

test("DesktopShortcutStore returns defaults when missing and persists updates atomically", async () => {
  const dir = await mkdtemp(join(tmpdir(), "jarvis-shortcut-store-"));
  try {
    const fixedNow = () => new Date("2030-01-10T08:00:00.000Z");
    const store = new DesktopShortcutStore(dir, fixedNow);

    const initial = await store.get();
    assert.deepEqual(initial, DEFAULT_SHORTCUT_CONFIG);

    const saved = await store.set({
      enabled: true,
      toggleWindow: "CommandOrControl+Shift+J",
      captureScreen: "CommandOrControl+Shift+S",
      pasteClipboard: "CommandOrControl+Shift+P"
    });
    assert.equal(saved.toggleWindow, "CommandOrControl+Shift+J");
    assert.equal(saved.updatedAt, "2030-01-10T08:00:00.000Z");

    const loaded = await store.get();
    assert.deepEqual(loaded, saved);

    const filePath = join(dir, "desktop", "desktop-shortcuts.json");
    const raw = await readFile(filePath, "utf8");
    assert.ok(raw.includes("CommandOrControl+Shift+S"));
    const info = await stat(filePath);
    assert.equal(info.mode & 0o777, 0o600);
  } finally {
    await rm(dir, { recursive: true, force: true });
  }
});
