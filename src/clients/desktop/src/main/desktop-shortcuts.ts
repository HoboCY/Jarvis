export type ShortcutAction = "toggleWindow" | "captureScreen" | "pasteClipboard";

export type DesktopShortcutConfig = {
  schemaVersion: 1;
  enabled: boolean;
  toggleWindow: string;
  captureScreen: string;
  pasteClipboard: string;
  updatedAt: string;
};

export type DesktopShortcutInput = {
  enabled: boolean;
  toggleWindow: string;
  captureScreen: string;
  pasteClipboard: string;
};

export type DesktopShortcutRegistrationMap = Record<ShortcutAction, boolean>;

export type DesktopShortcutStatus = {
  config: DesktopShortcutConfig;
  registered: DesktopShortcutRegistrationMap;
  screenPermission: string;
};

export const DEFAULT_SHORTCUT_CONFIG: DesktopShortcutConfig = {
  schemaVersion: 1,
  enabled: true,
  toggleWindow: "CommandOrControl+Shift+Space",
  captureScreen: "CommandOrControl+Shift+A",
  pasteClipboard: "CommandOrControl+Shift+V",
  updatedAt: "1970-01-01T00:00:00.000Z"
};

const VALID_MODIFIERS = new Set([
  "commandorcontrol",
  "cmdorctrl",
  "command",
  "cmd",
  "control",
  "ctrl",
  "alt",
  "option",
  "altgr",
  "shift",
  "super",
  "meta"
]);

const MAX_ACCELERATOR_LENGTH = 64;

export function normalizeAccelerator(raw: string): string {
  if (typeof raw !== "string") {
    return "";
  }
  return raw
    .split("+")
    .map(part => part.trim())
    .filter(part => part.length > 0)
    .join("+");
}

export function isValidAccelerator(accelerator: string): boolean {
  if (
    typeof accelerator !== "string"
    || accelerator.length === 0
    || accelerator.length > MAX_ACCELERATOR_LENGTH
  ) {
    return false;
  }

  for (let i = 0; i < accelerator.length; i += 1) {
    const code = accelerator.charCodeAt(i);
    if (code < 0x20 || code === 0x7f) {
      return false;
    }
  }

  const parts = accelerator.split("+");
  if (parts.length < 2 || parts.some(part => part.length === 0)) {
    return false;
  }

  const modifiers = parts.slice(0, -1);
  const key = parts[parts.length - 1] ?? "";
  if (!modifiers.every(mod => VALID_MODIFIERS.has(mod.toLowerCase()))) {
    return false;
  }
  if (VALID_MODIFIERS.has(key.toLowerCase())) {
    return false;
  }

  return /^[A-Za-z0-9[\]\\;',./`=-]+$/.test(key)
    || /^(Space|Tab|Return|Enter|Escape|Esc|Backspace|Delete|Insert|Home|End|PageUp|PageDown|Up|Down|Left|Right|F([1-9]|1[0-9]|2[0-4])|Plus|Minus)$/i.test(key);
}

export function validateShortcutConfig(
  input: unknown,
  now: () => Date = () => new Date()
): DesktopShortcutConfig {
  if (typeof input !== "object" || input === null || Array.isArray(input)) {
    throw new Error("Shortcut configuration must be an object.");
  }

  const record = input as Record<string, unknown>;
  if (typeof record.enabled !== "boolean") {
    throw new Error("Shortcut 'enabled' flag must be a boolean.");
  }

  const toggleWindow = normalizeAccelerator(typeof record.toggleWindow === "string" ? record.toggleWindow : "");
  const captureScreen = normalizeAccelerator(typeof record.captureScreen === "string" ? record.captureScreen : "");
  const pasteClipboard = normalizeAccelerator(typeof record.pasteClipboard === "string" ? record.pasteClipboard : "");

  if (!isValidAccelerator(toggleWindow)) {
    throw new Error("Invalid toggleWindow shortcut accelerator.");
  }
  if (!isValidAccelerator(captureScreen)) {
    throw new Error("Invalid captureScreen shortcut accelerator.");
  }
  if (!isValidAccelerator(pasteClipboard)) {
    throw new Error("Invalid pasteClipboard shortcut accelerator.");
  }

  const seen = new Set<string>([
    toggleWindow.toLowerCase(),
    captureScreen.toLowerCase(),
    pasteClipboard.toLowerCase()
  ]);
  if (seen.size !== 3) {
    throw new Error("Global shortcuts must not duplicate accelerators across actions.");
  }

  return {
    schemaVersion: 1,
    enabled: record.enabled,
    toggleWindow,
    captureScreen,
    pasteClipboard,
    updatedAt: now().toISOString()
  };
}

export type ShortcutRegistrar = {
  register: (accelerator: string, callback: () => void) => boolean;
  unregisterAll: () => void;
};

export type ShortcutCallbacks = Record<ShortcutAction, () => void>;

export class DesktopShortcutManager {
  private readonly registrar: ShortcutRegistrar;
  private readonly callbacks: ShortcutCallbacks;
  private lastRegistration: DesktopShortcutRegistrationMap = {
    toggleWindow: false,
    captureScreen: false,
    pasteClipboard: false
  };

  public constructor(registrar: ShortcutRegistrar, callbacks: ShortcutCallbacks) {
    this.registrar = registrar;
    this.callbacks = callbacks;
  }

  public apply(config: DesktopShortcutConfig): DesktopShortcutRegistrationMap {
    this.unregisterAllSafe();

    if (!config.enabled) {
      this.lastRegistration = {
        toggleWindow: false,
        captureScreen: false,
        pasteClipboard: false
      };
      return { ...this.lastRegistration };
    }

    this.lastRegistration = {
      toggleWindow: this.registerSafe(config.toggleWindow, this.callbacks.toggleWindow),
      captureScreen: this.registerSafe(config.captureScreen, this.callbacks.captureScreen),
      pasteClipboard: this.registerSafe(config.pasteClipboard, this.callbacks.pasteClipboard)
    };
    return { ...this.lastRegistration };
  }

  public getRegistrationMap(): DesktopShortcutRegistrationMap {
    return { ...this.lastRegistration };
  }

  public dispose(): void {
    this.unregisterAllSafe();
    this.lastRegistration = {
      toggleWindow: false,
      captureScreen: false,
      pasteClipboard: false
    };
  }

  private registerSafe(accelerator: string, callback: () => void): boolean {
    try {
      return Boolean(this.registrar.register(accelerator, callback));
    } catch {
      return false;
    }
  }

  private unregisterAllSafe(): void {
    try {
      this.registrar.unregisterAll();
    } catch {
      // Ignore cleanup errors during shutdown or re-registration.
    }
  }
}
