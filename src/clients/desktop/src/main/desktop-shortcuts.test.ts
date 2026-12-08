import { strict as assert } from "node:assert";
import { test } from "node:test";
import {
  DEFAULT_SHORTCUT_CONFIG,
  DesktopShortcutManager,
  isValidAccelerator,
  normalizeAccelerator,
  validateShortcutConfig
} from "./desktop-shortcuts.js";

test("normalizeAccelerator trims whitespace around plus signs", () => {
  assert.equal(normalizeAccelerator(" CommandOrControl + Shift + A "), "CommandOrControl+Shift+A");
});

test("isValidAccelerator validates modifiers, non-modifier key, and control char rejection", () => {
  assert.equal(isValidAccelerator("CommandOrControl+Shift+Space"), true);
  assert.equal(isValidAccelerator("Alt+F12"), true);
  assert.equal(isValidAccelerator("Space"), false);
  assert.equal(isValidAccelerator("CommandOrControl+Shift"), false);
  assert.equal(isValidAccelerator("InvalidMod+A"), false);
  assert.equal(isValidAccelerator("CommandOrControl+A\n"), false);
});

test("validateShortcutConfig rejects duplicate accelerators across actions", () => {
  assert.throws(() => validateShortcutConfig({
    enabled: true,
    toggleWindow: "CommandOrControl+Shift+Space",
    captureScreen: "commandorcontrol+shift+space",
    pasteClipboard: "CommandOrControl+Shift+V"
  }), /duplicate/i);
});

test("DesktopShortcutManager registers, tracks partial failures, disables, and disposes", () => {
  const calls: string[] = [];
  const registeredHandlers = new Map<string, () => void>();
  let unregisteredCount = 0;

  const manager = new DesktopShortcutManager({
    register: (accelerator, callback) => {
      if (accelerator === DEFAULT_SHORTCUT_CONFIG.captureScreen) {
        return false;
      }
      registeredHandlers.set(accelerator, callback);
      return true;
    },
    unregisterAll: () => {
      registeredHandlers.clear();
      unregisteredCount += 1;
    }
  }, {
    toggleWindow: () => calls.push("toggleWindow"),
    captureScreen: () => calls.push("captureScreen"),
    pasteClipboard: () => calls.push("pasteClipboard")
  });

  const status = manager.apply(DEFAULT_SHORTCUT_CONFIG);
  assert.deepEqual(status, {
    toggleWindow: true,
    captureScreen: false,
    pasteClipboard: true
  });

  registeredHandlers.get(DEFAULT_SHORTCUT_CONFIG.toggleWindow)?.();
  registeredHandlers.get(DEFAULT_SHORTCUT_CONFIG.pasteClipboard)?.();
  assert.deepEqual(calls, ["toggleWindow", "pasteClipboard"]);

  const disabledStatus = manager.apply({ ...DEFAULT_SHORTCUT_CONFIG, enabled: false });
  assert.deepEqual(disabledStatus, {
    toggleWindow: false,
    captureScreen: false,
    pasteClipboard: false
  });
  assert.equal(registeredHandlers.size, 0);

  manager.dispose();
  assert.ok(unregisteredCount >= 3);
});
