import { HubConnectionBuilder, type HubConnection } from "@microsoft/signalr";
import { app, BrowserWindow, clipboard, desktopCapturer, dialog, globalShortcut, ipcMain, Menu, nativeImage, Notification as ElectronNotification, safeStorage, screen, session, shell, systemPreferences, Tray } from "electron";
import { randomBytes, randomUUID } from "node:crypto";
import { chmodSync, writeFileSync } from "node:fs";
import { homedir, tmpdir } from "node:os";
import { isAbsolute, join, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import {
  getRendererEntryUrl,
  isAllowedExternalUrl,
  isAllowedNavigation,
  secureWebPreferences
} from "./security.js";
import {
  NotificationProjectionCache,
  createOverlayWindowOptions,
  shouldHideWindowOnClose
} from "./desktop-lifecycle.js";
import { resolveBackendBaseUrl } from "./backend-config.js";
import {
  BundledBackendManager,
  resolveBackendDataDirectory,
  resolveBundledApiExecutablePath
} from "./bundled-backend.js";
import {
  DesktopBearerStore,
  desktopBearerEnvironmentVariable,
  resolveDesktopBearer
} from "./desktop-bearer-store.js";
import { isUuid } from "./input-validation.js";
import { desktopSignalRLogLevel } from "./signalr-config.js";
import { wakeWordErrorCode } from "../wake-word-error.js";
import {
  sanitizeWakeWordError,
  SherpaWakeWordService,
  supportedWakeWord
} from "./wake-word-service.js";
import {
  createDesktopActionFailureError,
  createDesktopIpcFailure,
  createDesktopIpcSuccess,
  projectDesktopActionFailure,
  type DesktopActionFailureCode,
  type DesktopActionFailureKind,
  type DesktopIpcHandler
} from "../renderer/desktop-ipc.js";
import { configurePhase9bLiveProfile } from "./live-profile.js";
import { configurePhase9bLiveBudget } from "./phase9b-live-budget.js";
import { createPhase9bRealtimeObserver, phase9bObservationArguments } from "./phase9b-realtime-observation.js";
import {
  resolvePhase9bLiveRotationPolicy,
  type Phase9bLiveRotationPolicy
} from "./phase9b-live-rotation.js";
import {
  DesktopRealtimeSessionRegistry,
  DesktopShutdownCoordinator,
  type DesktopPendingConnectionIntent,
  type DesktopShutdownFallbackSession
} from "./desktop-shutdown.js";
import { DesktopConversationSelectionStore } from "./desktop-conversation-selection-store.js";
import {
  captureDesktopSource,
  computeBoundedCaptureSize,
  listDesktopCaptureSources,
  readClipboardPayload,
  type CaptureScreenResult
} from "./desktop-capture.js";
import {
  DesktopShortcutManager,
  type DesktopShortcutConfig,
  type DesktopShortcutStatus
} from "./desktop-shortcuts.js";
import { DesktopShortcutStore } from "./desktop-shortcut-store.js";
import { SignalRControlCoordinator } from "./signalr-controls.js";

type JsonRecord = Record<string, unknown>;
type BackendConnectionStateValue = "connecting" | "connected" | "reconnecting" | "disconnected";
type BackendConnectionState = {
  state: BackendConnectionStateValue;
  revision: number;
  error?: string;
};

function desktopActionFailure(kind: DesktopActionFailureKind, code: DesktopActionFailureCode): Error {
  return createDesktopActionFailureError(kind, code);
}

function backendHttpFailure(status: number): Error {
  switch (status) {
    case 400:
    case 405:
    case 422:
      return desktopActionFailure("terminal", "invalid_input");
    case 401:
      return desktopActionFailure("terminal", "unauthorized");
    case 403:
      return desktopActionFailure("terminal", "forbidden");
    case 404:
      return desktopActionFailure("terminal", "not_found");
    case 409:
      return desktopActionFailure("terminal", "conflict");
    case 410:
      return desktopActionFailure("terminal", "expired");
    case 408:
      return desktopActionFailure("retryable", "timeout");
    case 429:
      return desktopActionFailure("retryable", "backend_unavailable");
    default:
      return status >= 500 && status <= 599
        ? desktopActionFailure("retryable", "backend_unavailable")
        : desktopActionFailure("retryable", "unknown");
  }
}

function handleDesktopIpc(channel: string, handler: DesktopIpcHandler): void {
  ipcMain.handle(channel, async (event, ...args) => {
    try {
      return createDesktopIpcSuccess(await handler(event, ...args));
    } catch (reason) {
      return createDesktopIpcFailure(projectDesktopActionFailure(reason));
    }
  });
}

const backendBaseUrl = resolveBackendBaseUrl();
const clientHubPath = "/hubs/client";
const taskApiPath = "/api/v1/tasks";
const memoryFactApiPath = "/api/v1/memory-facts";
const notificationApiPath = "/api/v1/notifications";
const approvalApiPath = "/api/v1/approvals";
const nonTerminalTaskStatuses = new Set([
  "queued",
  "assigned",
  "running",
  "waitingForApproval",
  "waitingForUserInput",
  "recovering",
  "cancellationRequested"
]);
const rendererMountProbe = `(() => {
  const root = document.querySelector('#root');
  const wakeElement = document.querySelector('[data-wake-state]');
  const wakeBridge = window.jarvis;
  return {
    mounted: Boolean(root?.children.length),
    wakeBridgeAvailable: [
      wakeBridge?.startWakeWordDetection,
      wakeBridge?.stopWakeWordDetection,
      wakeBridge?.onWakeWordDetected,
      wakeBridge?.onWakeWordError
    ].every(value => typeof value === 'function'),
    wakeState: wakeElement?.getAttribute('data-wake-state') ?? null
  };
})()`;
const rendererMountProbeAttempts = 40;
const rendererMountProbeDelayMs = 50;

let mainWindow: BrowserWindow | undefined;
let overlayWindow: BrowserWindow | undefined;
let tray: Tray | undefined;
let shortcutStore: DesktopShortcutStore | undefined;
let shortcutManager: DesktopShortcutManager | undefined;
let currentShortcutConfig: DesktopShortcutConfig | undefined;
let signalRConnection: HubConnection | undefined;
let signalRControls: SignalRControlCoordinator | undefined;
let rendererEntryUrl: string | undefined;
let isQuitting = false;
let overlayHideTimer: NodeJS.Timeout | undefined;
let wakeWordService: SherpaWakeWordService | undefined;
let backendBearer: string | undefined;
let backendBearerConfigurationError: Error | undefined;
let conversationSelectionStore: DesktopConversationSelectionStore | undefined;
let backendConnectionState: BackendConnectionState = {
  state: "disconnected",
  revision: 0
};
const notificationProjectionCache = new NotificationProjectionCache();
const realtimeSessionRegistry = new DesktopRealtimeSessionRegistry();
const bundledBackendManager = new BundledBackendManager();

// This runs before Electron's single-instance lock and ready lifecycle so a
// live run receives a run-specific safeStorage namespace after its isolated
// profile and ownership marker have passed validation.
const phase9bLiveProfile = configurePhase9bLiveProfile(app);
const phase9bLiveBudget = configurePhase9bLiveBudget(phase9bLiveProfile);
const phase9bRealtimeObserver = createPhase9bRealtimeObserver(phase9bLiveProfile);
const phase9bLiveRotationPolicy: Phase9bLiveRotationPolicy | undefined =
  resolvePhase9bLiveRotationPolicy(phase9bLiveProfile, process.env);

function configureBackendBearer(canAutoProvisionBearer: boolean): void {
  try {
    const bearerStore = new DesktopBearerStore(
      join(app.getPath("userData"), "credentials", "local-api-bearer.bin"),
      safeStorage);
    const resolution = resolveDesktopBearer(
      process.env[desktopBearerEnvironmentVariable],
      bearerStore);
    if (!resolution.token && canAutoProvisionBearer) {
      const generatedToken = randomBytes(32).toString("base64url");
      try {
        bearerStore.write(generatedToken);
      } catch (persistError) {
        console.error(
          "The auto-generated Desktop backend bearer could not be persisted with macOS Keychain encryption.",
          persistError);
      }
      backendBearer = generatedToken;
      backendBearerConfigurationError = undefined;
    } else {
      backendBearer = resolution.token;
      backendBearerConfigurationError = resolution.token
        ? undefined
        : new Error(
          `The Desktop backend bearer is not configured. Launch Jarvis once with ${desktopBearerEnvironmentVariable}.`);
      if (resolution.persistenceError) {
        console.error(
          "The Desktop backend bearer is available for this process but could not be persisted with macOS Keychain encryption.",
          resolution.persistenceError);
      }
    }
  } catch (error) {
    backendBearer = undefined;
    backendBearerConfigurationError = error instanceof Error ? error : new Error(String(error));
  }

  backendConnectionState = {
    state: backendBearer ? "connecting" : "disconnected",
    revision: 0,
    ...(backendBearerConfigurationError?.message
      ? { error: backendBearerConfigurationError.message }
      : {})
  };
}

function wakeWordModelRoot(): string {
  const assetPath = fileURLToPath(new URL("../assets/sherpa-kws-wenetspeech-3.3M/", import.meta.url));
  if (!app.isPackaged) {
    return assetPath;
  }

  return assetPath.replace(`${sep}app.asar${sep}`, `${sep}app.asar.unpacked${sep}`);
}

function publishWakeWordEvent(channel: "wake-word:detected" | "wake-word:error", value?: string): void {
  if (mainWindow && !mainWindow.isDestroyed()) {
    mainWindow.webContents.send(
      channel,
      channel === "wake-word:error" ? wakeWordErrorCode : value);
  }
}

function stopWakeWordService(): void {
  try {
    wakeWordService?.stop();
  } catch (error) {
    console.error("Failed to stop local wake-word detection.", sanitizeWakeWordError(error).message);
  }
}

async function ensureMicrophoneAccess(): Promise<void> {
  if (process.platform !== "darwin") {
    return;
  }

  const status = systemPreferences.getMediaAccessStatus("microphone");
  if (status === "granted") {
    return;
  }
  if (status === "not-determined" && await systemPreferences.askForMediaAccess("microphone")) {
    return;
  }

  throw desktopActionFailure("retryable", "wake_unavailable");
}

function publishBackendConnectionState(
  window: BrowserWindow,
  state: BackendConnectionStateValue,
  error?: Error
): void {
  backendConnectionState = {
    state,
    revision: backendConnectionState.revision + 1,
    ...(error?.message ? { error: error.message } : {})
  };
  if (!window.isDestroyed()) {
    window.webContents.send("backend:connectionState", backendConnectionState);
  }
}

async function writeDesktopSmokeMarker(window: BrowserWindow): Promise<void> {
  const markerPath = process.env.JARVIS_DESKTOP_SMOKE_MARKER;
  const markerRoot = process.env.JARVIS_DESKTOP_SMOKE_ROOT;
  if (!markerPath || !markerRoot || !isAbsolute(markerPath) || !isAbsolute(markerRoot)) {
    return;
  }

  const temporaryRoot = resolve(tmpdir());
  const rootPath = resolve(markerRoot);
  const markerFullPath = resolve(markerPath);
  const rootFromTemporaryDirectory = relative(temporaryRoot, rootPath);
  const markerFromRoot = relative(rootPath, markerFullPath);
  if (rootPath === temporaryRoot
    || rootFromTemporaryDirectory.length === 0
    || rootFromTemporaryDirectory.startsWith("..")
    || isAbsolute(rootFromTemporaryDirectory)
    || markerFromRoot.length === 0
    || markerFromRoot.startsWith("..")
    || isAbsolute(markerFromRoot)) {
    return;
  }

  try {
    if (window.webContents.isLoading()) {
      await new Promise<void>((resolve, reject) => {
        const onFinished = (): void => {
          window.webContents.removeListener("did-fail-load", onFailed);
          resolve();
        };
        const onFailed = (): void => {
          window.webContents.removeListener("did-finish-load", onFinished);
          reject(new Error("The packaged renderer failed to load."));
        };
        window.webContents.once("did-finish-load", onFinished);
        window.webContents.once("did-fail-load", onFailed);
      });
    }

    for (let attempt = 0; attempt < rendererMountProbeAttempts; attempt++) {
      const rendererProbe = await window.webContents.executeJavaScript(rendererMountProbe) as {
        mounted?: unknown;
        wakeBridgeAvailable?: unknown;
        wakeState?: unknown;
      };
      if (rendererProbe?.mounted === true
        && rendererProbe.wakeBridgeAvailable === true
        && rendererProbe.wakeState === "standby") {
        writeFileSync(markerFullPath, `${JSON.stringify({
          backendBearerConfigured: Boolean(backendBearer && backendBearer.length >= 32),
          event: "renderer.ready",
          wakeBridgeAvailable: true,
          wakeState: "standby",
          pid: process.pid,
          version: app.getVersion(),
          occurredAt: Date.now()
        })}\n`, { encoding: "utf8", flag: "wx", mode: 0o600 });
        chmodSync(markerFullPath, 0o600);
        return;
      }

      await new Promise(resolve => setTimeout(resolve, rendererMountProbeDelayMs));
    }
  } catch {
    // The marker is an opt-in release-test seam and must not change runtime
    // startup behavior when the environment is not configured correctly.
  }
}

async function requestBackend(
  path: string,
  method: "GET" | "POST" | "PUT" | "DELETE",
  body?: unknown,
  idempotencyKey?: string
): Promise<unknown> {
  if (!backendBearer || backendBearer.length < 32) {
    throw desktopActionFailure("terminal", "not_configured");
  }

  const headers = new Headers({ Authorization: `Bearer ${backendBearer}` });
  if (body !== undefined) {
    headers.set("Content-Type", "application/json");
  }
  if (method === "POST") {
    if (!idempotencyKey || idempotencyKey.length > 200) {
      throw desktopActionFailure("terminal", "invalid_input");
    }
    headers.set("Idempotency-Key", idempotencyKey);
  }

  let response: Response;
  try {
    response = await fetch(new URL(path, backendBaseUrl), {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body)
    });
  } catch (reason) {
    const isTimeout = reason instanceof Error
      && (reason.name === "AbortError" || reason.name === "TimeoutError");
    throw desktopActionFailure("retryable", isTimeout ? "timeout" : "backend_unavailable");
  }
  if (!response.ok) {
    throw backendHttpFailure(response.status);
  }

  return response.json();
}

function trustedRendererTarget() {
  const contents = mainWindow?.webContents;
  if (contents === undefined
    || contents.isDestroyed()
    || rendererEntryUrl === undefined
    || contents.mainFrame.url !== rendererEntryUrl) {
    return undefined;
  }

  return {
    sender: contents as object,
    frame: contents.mainFrame as object,
    isDestroyed: () => contents.isDestroyed(),
    send: (channel: "app:prepareShutdown", value: { requestId: string }) => {
      contents.send(channel, value);
    }
  };
}

function isTrustedRendererEvent(event: unknown): boolean {
  const contents = mainWindow?.webContents;
  return contents !== undefined
    && !contents.isDestroyed()
    && typeof event === "object"
    && event !== null
    && "sender" in event
    && event.sender === contents
    && "senderFrame" in event
    && event.senderFrame === contents.mainFrame
    && contents.mainFrame.url === rendererEntryUrl;
}

async function fallbackMainRealtimeSession(session: DesktopShutdownFallbackSession): Promise<void> {
  if (backendBearer === undefined || backendBearer !== session.bearer) {
    throw desktopActionFailure("terminal", "not_configured");
  }

  const idempotencyKey = session.idempotencyKey
    ?? realtimeSessionRegistry.getPendingTerminalIdempotencyKey(session.sessionId)
    ?? randomUUID();
  const terminalIntent = session.terminalIntent;
  const runTerminal = session.takeoverPendingTerminal
    ? realtimeSessionRegistry.takeoverPendingTerminal.bind(realtimeSessionRegistry)
    : realtimeSessionRegistry.runPendingTerminal.bind(realtimeSessionRegistry);
  await runTerminal(session.sessionId, async () => {
    await requestBackend(
      `/api/v1/realtime/sessions/${encodeURIComponent(session.sessionId)}/ended`,
      "POST",
      { reason: terminalIntent?.reason ?? session.reason, status: terminalIntent?.status ?? session.status },
      idempotencyKey);
    realtimeSessionRegistry.markTerminalCompleted(session.sessionId);
  }, {
    idempotencyKey,
    intent: terminalIntent ?? { reason: session.reason, status: session.status }
  });
}

async function recoverPendingMainRealtimeConnection(
  intent: DesktopPendingConnectionIntent
): Promise<void> {
  if (realtimeSessionRegistry.isTerminalCompleted(intent.sessionId)) {
    return;
  }
  try {
    await realtimeSessionRegistry.takeoverPendingConnection(intent, async () => {
      if (backendBearer === undefined || backendBearer !== intent.bearer) {
        throw desktopActionFailure("terminal", "not_configured");
      }
      await requestBackend(
        `/api/v1/realtime/sessions/${encodeURIComponent(intent.sessionId)}/connected`,
        "POST",
        { externalSessionId: intent.externalSessionId },
        intent.idempotencyKey);
      if (!realtimeSessionRegistry.acceptPendingConnectionDuringShutdown(intent)) {
        throw desktopActionFailure("terminal", "cancelled");
      }
      await fallbackMainRealtimeSession({
        sessionId: intent.sessionId,
        externalSessionId: intent.externalSessionId,
        ...(intent.bearer === undefined ? {} : { bearer: intent.bearer }),
        reason: "desktop-quit-main-fallback",
        status: "disconnected"
      });
    });
  } catch (error) {
    if (realtimeSessionRegistry.isTerminalCompleted(intent.sessionId)) {
      return;
    }
    throw error;
  }
}

const shutdownCoordinator = new DesktopShutdownCoordinator({
  getRendererTarget: trustedRendererTarget,
  getActiveSession: () => realtimeSessionRegistry.activeSession,
  fallbackMainSession: fallbackMainRealtimeSession,
  clearSession: sessionId => realtimeSessionRegistry.clearIfCurrent(sessionId),
  freeze: () => {
    isQuitting = true;
    realtimeSessionRegistry.freeze();
  },
  stopWake: () => stopWakeWordService(),
  stopSignalR: async () => {
    const connection = signalRConnection;
    signalRConnection = undefined;
    signalRControls = undefined;
    await connection?.stop();
    await bundledBackendManager.stop();
  },
  waitForPendingOperations: () => realtimeSessionRegistry.waitForPendingOperations(),
  getPendingConnectionIntents: () => realtimeSessionRegistry.getPendingConnectionIntents(),
  recoverPendingConnection: recoverPendingMainRealtimeConnection,
  getRegisteredSessions: () => realtimeSessionRegistry.getRegisteredSessions(),
  getPendingTerminalSessions: () => realtimeSessionRegistry.getPendingTerminalSessions(),
  getPendingTerminalIdempotencyKey: sessionId =>
    realtimeSessionRegistry.getPendingTerminalIdempotencyKey(sessionId),
  getPendingTerminalIntent: sessionId =>
    realtimeSessionRegistry.getPendingTerminalIntent(sessionId),
  closeWindows: () => {
    overlayWindow?.destroy();
    mainWindow?.destroy();
  },
  continueQuit: () => app.quit()
});

function record(value: unknown): JsonRecord {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    throw desktopActionFailure("terminal", "invalid_input");
  }
  return value as JsonRecord;
}

function isSignalREnvelope(value: unknown): value is JsonRecord {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    return false;
  }

  const envelope = value as JsonRecord;
  return typeof envelope.eventId === "string"
    && envelope.eventId.length > 0
    && envelope.eventId.length <= 200
    && typeof envelope.occurredAt === "number"
    && Number.isFinite(envelope.occurredAt)
    && typeof envelope.type === "string"
    && envelope.type.length > 0
    && typeof envelope.payload === "object"
    && envelope.payload !== null
    && !Array.isArray(envelope.payload);
}

function requiredString(value: unknown, _name: string, maxLength = 200): string {
  if (typeof value !== "string" || value.trim().length === 0 || value.length > maxLength) {
    throw desktopActionFailure("terminal", "invalid_input");
  }
  return value.trim();
}

function requiredUuid(value: unknown, name: string): string {
  const normalized = requiredString(value, name, 36);
  if (!isUuid(normalized)) {
    throw desktopActionFailure("terminal", "invalid_input");
  }
  return normalized;
}

function requiredBody(value: unknown): JsonRecord {
  return record(value);
}

function optionalString(value: unknown, name: string, maxLength = 200): string | undefined {
  if (value === undefined || value === null || value === "") {
    return undefined;
  }

  return requiredString(value, name, maxLength);
}

function requiredStringArray(value: unknown, _name: string, maxItems = 100): string[] {
  if (!Array.isArray(value) || value.length > maxItems) {
    throw desktopActionFailure("terminal", "invalid_input");
  }

  return value.map(item => requiredString(item, _name));
}

function optionalStringArray(value: unknown, name: string, maxItems = 100): string[] {
  if (value === undefined || value === null) {
    return [];
  }

  return requiredStringArray(value, name, maxItems);
}

function boundedUserInputAnswers(value: unknown): Record<string, { answers: string[] }> {
  const input = requiredBody(value);
  const entries = Object.entries(input);
  if (entries.length < 1 || entries.length > 3) {
    throw desktopActionFailure("terminal", "invalid_input");
  }

  let totalLength = 0;
  const answers: Record<string, { answers: string[] }> = {};
  for (const [questionId, answerValue] of entries) {
    const normalizedQuestionId = requiredString(questionId, "questionId", 200);
    const answerRecord = requiredBody(answerValue);
    if (!Array.isArray(answerRecord.answers)
      || answerRecord.answers.length < 1
      || answerRecord.answers.length > 20) {
      throw desktopActionFailure("terminal", "invalid_input");
    }

    const normalizedAnswers = answerRecord.answers.map(answer => requiredString(answer, "answer", 4_000));
    totalLength += normalizedAnswers.reduce((sum, answer) => sum + answer.length, 0);
    if (totalLength > 20_000) {
      throw desktopActionFailure("terminal", "invalid_input");
    }
    answers[normalizedQuestionId] = { answers: normalizedAnswers };
  }

  return answers;
}

function requiredUuidArray(value: unknown, name: string, maxItems = 100): string[] {
  return requiredStringArray(value, name, maxItems).map(item => {
    if (!isUuid(item)) {
      throw desktopActionFailure("terminal", "invalid_input");
    }
    return item;
  });
}

function optionalCapabilityEnvelope(value: unknown): JsonRecord | null {
  if (value === null || value === undefined) {
    return null;
  }

  const envelope = requiredBody(value);
  for (const name of ["readFiles", "writeFiles", "runCommands", "network"] as const) {
    if (typeof envelope[name] !== "boolean") {
      throw desktopActionFailure("terminal", "invalid_input");
    }
  }
  if (!Array.isArray(envelope.allowedRoots) || envelope.allowedRoots.length > 20) {
    throw desktopActionFailure("terminal", "invalid_input");
  }

  return {
    readFiles: envelope.readFiles,
    writeFiles: envelope.writeFiles,
    runCommands: envelope.runCommands,
    network: envelope.network,
    allowedRoots: envelope.allowedRoots.map(root =>
      requiredString(root, "capabilityEnvelope.allowedRoots", 4_000))
  };
}

function createMainWindow(rendererEntryUrl: string): BrowserWindow {
  const window = new BrowserWindow({
    width: 1280,
    height: 900,
    minWidth: 860,
    minHeight: 620,
    webPreferences: {
      ...secureWebPreferences,
      additionalArguments: phase9bObservationArguments(phase9bLiveProfile),
      preload: new URL("../preload/index.cjs", import.meta.url).pathname
    }
  });

  window.webContents.on("will-navigate", (event, url) => {
    if (isAllowedNavigation(url, rendererEntryUrl)) {
      return;
    }

    event.preventDefault();
    if (isAllowedExternalUrl(url)) {
      void shell.openExternal(url);
    }
  });

  window.webContents.setWindowOpenHandler(({ url }) => {
    if (isAllowedExternalUrl(url)) {
      void shell.openExternal(url);
    }
    return { action: "deny" };
  });

  let initialLoadRetries = 0;
  window.webContents.on("did-fail-load", (_event, _errorCode, _errorDescription, _validatedUrl, isMainFrame) => {
    if (!isMainFrame || window.isDestroyed() || isQuitting || initialLoadRetries >= 3) {
      return;
    }
    initialLoadRetries += 1;
    setTimeout(() => {
      if (!window.isDestroyed() && !isQuitting) {
        void window.loadURL(rendererEntryUrl);
      }
    }, 400);
  });

  void window.loadURL(rendererEntryUrl);
  return window;
}

function createOverlayWindow(): BrowserWindow {
  const entryUrl = new URL("../renderer/overlay.html", import.meta.url).href;
  const window = new BrowserWindow(createOverlayWindowOptions(
    new URL("../preload/overlay.cjs", import.meta.url).pathname));
  window.setAlwaysOnTop(true, "floating");
  window.webContents.on("will-navigate", event => event.preventDefault());
  window.webContents.setWindowOpenHandler(() => ({ action: "deny" }));
  window.on("closed", () => {
    if (overlayWindow === window) {
      overlayWindow = undefined;
    }
  });
  void window.loadURL(entryUrl);
  return window;
}

function showNativeSystemNotification(projection: { title: string; body: string }): void {
  try {
    if (!ElectronNotification.isSupported()) {
      return;
    }

    const native = new ElectronNotification({
      title: projection.title,
      body: projection.body,
      silent: false
    });
    native.on("click", () => {
      const target = ensureMainWindow();
      if (target && !target.isDestroyed()) {
        if (target.isMinimized()) {
          target.restore();
        }
        target.show();
        target.focus();
      }
      app.focus({ steal: true });
    });
    native.show();
  } catch {
    // Native OS notifications are best-effort and must never fail SignalR dispatch.
  }
}

function showNotificationOverlay(value: unknown): void {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    return;
  }

  const payload = value as Record<string, unknown>;
  const projection = notificationProjectionCache.accept({
    id: payload.notificationId,
    title: payload.title,
    body: payload.body
  });
  if (!projection) {
    return;
  }

  showNativeSystemNotification(projection);

  overlayWindow ??= createOverlayWindow();
  const send = (): void => {
    if (!overlayWindow || overlayWindow.isDestroyed()) {
      return;
    }
    overlayWindow.webContents.send("overlay:notification", projection);
    overlayWindow.showInactive();
    if (overlayHideTimer) {
      clearTimeout(overlayHideTimer);
    }
    overlayHideTimer = setTimeout(() => overlayWindow?.hide(), 6_000);
  };
  if (overlayWindow.webContents.isLoading()) {
    overlayWindow.webContents.once("did-finish-load", send);
  } else {
    send();
  }
}

function configureMainWindow(window: BrowserWindow): void {
  window.on("close", event => {
    if (!shouldHideWindowOnClose(isQuitting)) {
      return;
    }

    event.preventDefault();
    window.hide();
  });
  window.on("closed", () => {
    if (mainWindow === window) {
      stopWakeWordService();
      mainWindow = undefined;
    }
  });
  window.on("show", updateTrayMenu);
  window.on("hide", updateTrayMenu);
}

function ensureMainWindow(): BrowserWindow | undefined {
  if (isQuitting) {
    return undefined;
  }
  if (mainWindow && !mainWindow.isDestroyed()) {
    mainWindow.show();
    mainWindow.focus();
    return mainWindow;
  }
  if (!rendererEntryUrl) {
    return undefined;
  }

  mainWindow = createMainWindow(rendererEntryUrl);
  configureMainWindow(mainWindow);
  signalRConnection ??= startSignalR(mainWindow);
  return mainWindow;
}

function getScreenPermissionStatus(): string {
  if (process.platform !== "darwin") {
    return "granted";
  }
  try {
    return systemPreferences.getMediaAccessStatus("screen");
  } catch {
    return "unknown";
  }
}

function sendQuickActionToRenderer(
  window: BrowserWindow | undefined,
  payload: Record<string, unknown>
): void {
  if (!window || window.isDestroyed()) {
    return;
  }
  const dispatch = (): void => {
    if (!window.isDestroyed()) {
      window.webContents.send("desktop:quickAction", payload);
    }
  };
  if (window.webContents.isLoading()) {
    window.webContents.once("did-finish-load", dispatch);
  } else {
    dispatch();
  }
}

async function performScreenCapture(options: {
  sourceId?: string;
  hideWindow?: boolean;
}): Promise<CaptureScreenResult> {
  const permissionStatus = getScreenPermissionStatus();
  if (permissionStatus === "denied" || permissionStatus === "restricted") {
    return { ok: false, errorCode: "screen_permission_denied" };
  }

  const cursorPoint = screen.getCursorScreenPoint();
  const display = screen.getDisplayNearestPoint(cursorPoint);
  const thumbnailSize = computeBoundedCaptureSize(
    display.size.width,
    display.size.height,
    display.scaleFactor || 1
  );

  const shouldTemporarilyHide = !options.sourceId
    && options.hideWindow !== false
    && Boolean(mainWindow && !mainWindow.isDestroyed() && mainWindow.isVisible());

  if (shouldTemporarilyHide && mainWindow && !mainWindow.isDestroyed()) {
    mainWindow.hide();
    await new Promise<void>(resolveWait => setTimeout(resolveWait, 180));
  }

  try {
    return await captureDesktopSource(desktopCapturer, {
      permissionStatus,
      sourceId: options.sourceId,
      displayId: String(display.id),
      thumbnailSize
    });
  } finally {
    if (shouldTemporarilyHide) {
      const target = ensureMainWindow();
      if (target && !target.isDestroyed()) {
        app.focus({ steal: true });
      }
    }
  }
}

function toggleMainWindowQuickly(): void {
  if (mainWindow && !mainWindow.isDestroyed() && mainWindow.isVisible() && mainWindow.isFocused()) {
    mainWindow.hide();
    return;
  }
  const target = ensureMainWindow();
  if (target) {
    app.focus({ steal: true });
    sendQuickActionToRenderer(target, { action: "focusComposer" });
  }
}

async function triggerShortcutCapture(): Promise<void> {
  const result = await performScreenCapture({ hideWindow: true });
  const target = ensureMainWindow();
  if (!target) {
    return;
  }
  app.focus({ steal: true });
  if (result.ok) {
    sendQuickActionToRenderer(target, {
      action: "attachCapturedImage",
      fileName: result.fileName,
      contentType: result.contentType,
      base64Data: result.base64Data
    });
  } else {
    sendQuickActionToRenderer(target, {
      action: "captureError",
      errorCode: result.errorCode
    });
  }
}

function triggerShortcutPaste(): void {
  const target = ensureMainWindow();
  if (!target) {
    return;
  }
  app.focus({ steal: true });
  sendQuickActionToRenderer(target, { action: "pasteClipboard" });
}

function updateTrayMenu(): void {
  if (!tray) {
    return;
  }

  const visible = mainWindow?.isVisible() ?? false;
  tray.setContextMenu(Menu.buildFromTemplate([
    {
      label: visible ? "Hide Jarvis" : "Show Jarvis",
      click: () => {
        if (visible) {
          mainWindow?.hide();
        } else {
          ensureMainWindow();
        }
      }
    },
    {
      label: "截屏提问",
      click: () => {
        void triggerShortcutCapture();
      }
    },
    {
      label: "粘贴剪贴板提问",
      click: () => {
        triggerShortcutPaste();
      }
    },
    { type: "separator" },
    {
      label: "Quit",
      click: () => {
        app.quit();
      }
    }
  ]));
}

function createTray(): void {
  const icon = nativeImage.createFromPath(fileURLToPath(new URL("../assets/JarvisTemplate.png", import.meta.url)));
  const highResolutionIcon = nativeImage.createFromPath(fileURLToPath(new URL("../assets/JarvisTemplate@2x.png", import.meta.url)));
  if (!icon.isEmpty() && !highResolutionIcon.isEmpty()) {
    icon.addRepresentation({
      scaleFactor: 2.0,
      buffer: highResolutionIcon.toPNG()
    });
  }
  if (icon.isEmpty()) {
    throw new Error("The packaged Jarvis tray template asset could not be loaded.");
  }
  icon.setTemplateImage(true);
  tray = new Tray(icon);
  tray.setToolTip("Jarvis");
  tray.on("click", () => ensureMainWindow());
  updateTrayMenu();
}

function startSignalR(window: BrowserWindow): HubConnection | undefined {
  if (isQuitting) {
    return undefined;
  }
  const bearer = backendBearer;
  if (!bearer || bearer.length < 32) {
    return undefined;
  }

  const connection = new HubConnectionBuilder()
    .withUrl(new URL(clientHubPath, backendBaseUrl).toString(), {
      accessTokenFactory: () => bearer
    })
    .configureLogging(desktopSignalRLogLevel)
    .withAutomaticReconnect()
    .build();
  const controls = new SignalRControlCoordinator(
    () => signalRConnection ?? connection,
    (state, error) => publishBackendConnectionState(window, state, error));
  signalRControls = controls;

  for (const eventType of [
    "task.updated",
    "task.eventAdded",
    "notification.created",
    "notification.updated",
    "approval.required",
    "approval.resolved",
    "conversation.summaryUpdated",
    "message.assistant.created",
    "message.assistant.delta",
    "realtime.sessionInvalidated",
    "email.connectionUpdated"
  ]) {
    connection.on(eventType, envelope => {
      if (!isSignalREnvelope(envelope)) {
        return;
      }
      if (eventType === "notification.created") {
        showNotificationOverlay(envelope.payload);
      }
      if (eventType === "email.connectionUpdated" && !window.isDestroyed()) {
        if (window.isMinimized()) {
          window.restore();
        }
        window.show();
        window.focus();
        app.focus({ steal: true });
      }
      if (!window.isDestroyed()) {
        window.webContents.send("backend:event", envelope);
      }
    });
  }

  connection.onreconnecting(error => controls.reportConnectionState("reconnecting", error));
  connection.onreconnected(() => controls.reportConnectionState("connected"));
  connection.onclose(error => controls.reportConnectionState("disconnected", error));
  void connection.start()
    .then(() => controls.reportConnectionState("connected"))
    .catch(error => controls.reportConnectionState(
      "disconnected", error instanceof Error ? error : undefined));
  return connection;
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.whenReady().then(async () => {
    phase9bLiveBudget?.attach(session.defaultSession);
    const bundledApiExecutable = resolveBundledApiExecutablePath({
      isPackaged: app.isPackaged,
      resourcesPath: process.resourcesPath
    });
    configureBackendBearer(Boolean(bundledApiExecutable));
    conversationSelectionStore = new DesktopConversationSelectionStore(app.getPath("userData"));
    wakeWordService = new SherpaWakeWordService({
      modelRoot: wakeWordModelRoot(),
      onDetected: () => publishWakeWordEvent("wake-word:detected"),
      onError: error => {
        console.error("Local wake-word detection failed.", sanitizeWakeWordError(error).message);
        publishWakeWordEvent("wake-word:error", wakeWordErrorCode);
      }
    });
    handleDesktopIpc("app:getVersion", () => app.getVersion());
    handleDesktopIpc("app:shutdownAcknowledged", (event, value: unknown) => {
      const contents = mainWindow?.webContents;
      if (contents === undefined || contents.isDestroyed()
        || typeof event !== "object" || event === null
        || !("sender" in event) || event.sender !== contents
        || !("senderFrame" in event) || event.senderFrame !== contents.mainFrame
        || contents.mainFrame.url !== rendererEntryUrl) {
        throw desktopActionFailure("terminal", "forbidden");
      }
      const input = requiredBody(value);
      if (Object.keys(input).some(key => key !== "requestId" && key !== "status")) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const requestId = requiredUuid(input.requestId, "requestId");
      const status = input.status;
      if (status !== "completed" && status !== "failed") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      if (!shutdownCoordinator.handleShutdownAck({
        sender: contents,
        frame: contents.mainFrame,
        requestId,
        status
      })) {
        throw desktopActionFailure("terminal", "forbidden");
      }
    });
    if (phase9bRealtimeObserver !== undefined) {
      handleDesktopIpc("phase9b:observeRealtimeConnection", (event, value: unknown) => {
        const contents = mainWindow?.webContents;
        if (contents === undefined || typeof event !== "object" || event === null
            || !("sender" in event) || event.sender !== contents
            || !("senderFrame" in event) || event.senderFrame !== contents.mainFrame
            || contents.mainFrame.url !== rendererEntryUrl) {
          throw desktopActionFailure("terminal", "forbidden");
        }
        phase9bRealtimeObserver(value);
      });
      handleDesktopIpc("phase9b:getRealtimeRotationPolicy", (event) => {
        const contents = mainWindow?.webContents;
        if (contents === undefined || typeof event !== "object" || event === null
            || !("sender" in event) || event.sender !== contents
            || !("senderFrame" in event) || event.senderFrame !== contents.mainFrame
            || contents.mainFrame.url !== rendererEntryUrl) {
          throw desktopActionFailure("terminal", "forbidden");
        }
        return phase9bLiveRotationPolicy ?? null;
      });
      handleDesktopIpc("phase9b:pauseSignalR", async (event) => {
        const contents = mainWindow?.webContents;
        if (contents === undefined || typeof event !== "object" || event === null
            || !("sender" in event) || event.sender !== contents
            || !("senderFrame" in event) || event.senderFrame !== contents.mainFrame
            || contents.mainFrame.url !== rendererEntryUrl) {
          throw desktopActionFailure("terminal", "forbidden");
        }
        if (isQuitting) {
          throw desktopActionFailure("terminal", "cancelled");
        }
        return await signalRControls?.pause() ?? "disconnected";
      });
      handleDesktopIpc("phase9b:resumeSignalR", async (event) => {
        const contents = mainWindow?.webContents;
        if (contents === undefined || typeof event !== "object" || event === null
            || !("sender" in event) || event.sender !== contents
            || !("senderFrame" in event) || event.senderFrame !== contents.mainFrame
            || contents.mainFrame.url !== rendererEntryUrl) {
          throw desktopActionFailure("terminal", "forbidden");
        }
        if (isQuitting) {
          throw desktopActionFailure("terminal", "cancelled");
        }
        return await signalRControls?.resume() ?? "disconnected";
      });
      handleDesktopIpc("phase9b:getSignalRState", (event) => {
        const contents = mainWindow?.webContents;
        if (contents === undefined || typeof event !== "object" || event === null
            || !("sender" in event) || event.sender !== contents
            || !("senderFrame" in event) || event.senderFrame !== contents.mainFrame
            || contents.mainFrame.url !== rendererEntryUrl) {
          throw desktopActionFailure("terminal", "forbidden");
        }
        return signalRControls?.getState() ?? "disconnected";
      });
    }
    handleDesktopIpc("wake-word:start", async (_event, value: unknown) => {
      try {
        const input = requiredBody(value);
        const keyword = requiredString(input.keyword, "keyword", 20);
        if (keyword !== supportedWakeWord) {
          throw desktopActionFailure("terminal", "invalid_input");
        }
        await ensureMicrophoneAccess();
        wakeWordService?.start(keyword);
      } catch (error) {
        console.error("Local wake-word detection could not start.", sanitizeWakeWordError(error).message);
        throw desktopActionFailure("retryable", "wake_unavailable");
      }
    });
    handleDesktopIpc("wake-word:stop", () => {
      try {
        wakeWordService?.stop();
      } catch (error) {
        console.error("Local wake-word detection could not stop.", sanitizeWakeWordError(error).message);
        throw desktopActionFailure("retryable", "wake_unavailable");
      }
    });
    handleDesktopIpc("backend:getConnectionState", () => backendConnectionState);
    handleDesktopIpc("conversationSelection:get", async event => {
      if (!isTrustedRendererEvent(event)) {
        throw desktopActionFailure("terminal", "forbidden");
      }
      return await conversationSelectionStore?.get() ?? null;
    });
    handleDesktopIpc("conversationSelection:set", async (event, value: unknown) => {
      if (!isTrustedRendererEvent(event)) {
        throw desktopActionFailure("terminal", "forbidden");
      }
      const input = requiredBody(value);
      if (Object.keys(input).some(key => key !== "conversationId")) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return await conversationSelectionStore?.set(requiredUuid(input.conversationId, "conversationId"));
    });
    handleDesktopIpc("conversationSelection:clear", async event => {
      if (!isTrustedRendererEvent(event)) {
        throw desktopActionFailure("terminal", "forbidden");
      }
      await conversationSelectionStore?.clear();
    });
    handleDesktopIpc("backend:getDiagnostics", () => requestBackend("/api/v1/diagnostics", "GET"));
    handleDesktopIpc("backend:getDesktopDevice", () =>
      requestBackend("/api/v1/realtime/desktop-device", "POST", {}, randomUUID()));
    handleDesktopIpc("backend:createMobilePairing", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend(
        "/api/v1/mobile-pairings",
        "POST",
        {
          deviceName: requiredString(input.deviceName, "deviceName"),
          platform: requiredString(input.platform, "platform", 64),
          capabilities: optionalStringArray(input.capabilities, "capabilities", 50)
        },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:createConversation", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend(
        "/api/v1/conversations",
        "POST",
        { title: typeof input.title === "string" ? input.title.slice(0, 500) : null },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:listConversations", (_event, value: unknown) => {
      const input = value === undefined || value === null ? {} : requiredBody(value);
      const rawLimit = input.limit;
      const limit = typeof rawLimit === "number" && Number.isSafeInteger(rawLimit) && rawLimit >= 1 && rawLimit <= 50
        ? rawLimit
        : 20;
      return requestBackend(`/api/v1/conversations?limit=${limit}`, "GET");
    });
    handleDesktopIpc("backend:getConversation", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend(
        `/api/v1/conversations/${encodeURIComponent(requiredString(input.conversationId, "conversationId"))}`,
        "GET");
    });
    handleDesktopIpc("backend:addTypedMessage", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend(
        `/api/v1/conversations/${encodeURIComponent(requiredString(input.conversationId, "conversationId"))}/messages/typed`,
        "POST",
        {
          clientRequestId: requiredString(input.clientRequestId, "clientRequestId"),
          text: requiredString(input.text, "text", 100_000),
          replyMode: "text",
          realtimeSessionId: typeof input.realtimeSessionId === "string"
            ? requiredString(input.realtimeSessionId, "realtimeSessionId")
            : null
        },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:getVoiceTurn", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend(`/api/v1/conversations/${requiredUuid(input.conversationId, "conversationId")}/turns/voice/${requiredUuid(input.turnId, "turnId")}`, "GET");
    });
    handleDesktopIpc("backend:sendTextTurn", (_event, value: unknown) => {
      const input = requiredBody(value);
      const conversationId = requiredUuid(input.conversationId, "conversationId");
      const preferredDeviceId = input.preferredDeviceId === undefined || input.preferredDeviceId === null || input.preferredDeviceId === ""
        ? null
        : requiredUuid(input.preferredDeviceId, "preferredDeviceId");
      const allowedRoots = input.allowedRoots === undefined || input.allowedRoots === null
        ? []
        : Array.isArray(input.allowedRoots) && input.allowedRoots.length <= 20
          ? input.allowedRoots.map(item => requiredString(item, "allowedRoots", 4_000))
          : (() => { throw desktopActionFailure("terminal", "invalid_input"); })();
      const attachmentIds = input.attachmentIds === undefined || input.attachmentIds === null
        ? undefined
        : Array.isArray(input.attachmentIds) && input.attachmentIds.length <= 8
          ? input.attachmentIds.map(item => requiredUuid(item, "attachmentIds"))
          : (() => { throw desktopActionFailure("terminal", "invalid_input"); })();
      const turn = {
        clientRequestId: requiredString(input.clientRequestId, "clientRequestId"),
        text: requiredString(input.text, "text", 100_000),
        preferredDeviceId,
        allowedRoots,
        allowWriteFiles: input.allowWriteFiles === true,
        allowRunCommands: input.allowRunCommands === true,
        allowNetwork: input.allowNetwork === true,
        ...(attachmentIds && attachmentIds.length > 0 ? { attachmentIds } : {})
      };
      const key = requiredString(input.idempotencyKey, "idempotencyKey");
      const path = `/api/v1/conversations/${encodeURIComponent(conversationId)}/turns`;
      if (input.realtimeSessionId !== undefined) {
        const realtimeSessionId = requiredUuid(input.realtimeSessionId, "realtimeSessionId");
        return requestBackend(path + "/voice", "POST", { realtimeSessionId, turn }, key);
      }
      return requestBackend(path + "/text", "POST", turn, key);
    });
    handleDesktopIpc("desktop:selectWorkspaceDirectory", async () => {
      if (isQuitting) {
        return { canceled: true };
      }
      const options: Electron.OpenDialogOptions = {
        title: "选择 Jarvis 授权工作目录",
        properties: ["openDirectory"]
      };
      const result = mainWindow && !mainWindow.isDestroyed()
        ? await dialog.showOpenDialog(mainWindow, options)
        : await dialog.showOpenDialog(options);
      if (result.canceled || result.filePaths.length === 0) {
        return { canceled: true };
      }
      return { canceled: false, path: result.filePaths[0] };
    });
    handleDesktopIpc("backend:listEmailAccounts", () =>
      requestBackend("/api/v1/email/accounts", "GET"));
    handleDesktopIpc("backend:connectEmailAccount", async (_event, value: unknown) => {
      const input = requiredBody(value);
      const provider = requiredString(input.provider, "provider", 32).toLowerCase();
      if (provider !== "outlook" && provider !== "gmail") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const started = await requestBackend(
        `/api/v1/email/oauth/${encodeURIComponent(provider)}/start`,
        "POST",
        undefined,
        randomUUID());
      const payload = record(started);
      const authorizationUrl = requiredString(payload.authorizationUrl, "authorizationUrl", 4_000);
      if (!isAllowedExternalUrl(authorizationUrl)) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      await shell.openExternal(authorizationUrl);
      return {
        opened: true,
        provider,
        expiresAtMs: typeof payload.expiresAtMs === "number" ? payload.expiresAtMs : undefined
      };
    });
    handleDesktopIpc("backend:disconnectEmailAccount", (_event, value: unknown) => {
      const input = requiredBody(value);
      const provider = requiredString(input.provider, "provider", 32).toLowerCase();
      if (provider !== "outlook" && provider !== "gmail") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return requestBackend(`/api/v1/email/accounts/${encodeURIComponent(provider)}`, "DELETE");
    });
    handleDesktopIpc("backend:getEmailMonitor", () =>
      requestBackend("/api/v1/email/monitor", "GET"));
    handleDesktopIpc("backend:updateEmailMonitor", (_event, value: unknown) => {
      const input = requiredBody(value);
      if (typeof input.enabled !== "boolean"
        || typeof input.intervalMinutes !== "number"
        || !Number.isSafeInteger(input.intervalMinutes)
        || typeof input.maxEmailsPerCheck !== "number"
        || !Number.isSafeInteger(input.maxEmailsPerCheck)
        || typeof input.useAiClassification !== "boolean"
        || (input.autoMarkReadOnList !== undefined && typeof input.autoMarkReadOnList !== "boolean")) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return requestBackend(
        "/api/v1/email/monitor",
        "PUT",
        {
          enabled: input.enabled,
          intervalMinutes: input.intervalMinutes,
          maxEmailsPerCheck: input.maxEmailsPerCheck,
          useAiClassification: input.useAiClassification,
          vipSenders: optionalStringArray(input.vipSenders, "vipSenders", 50),
          importantKeywords: optionalStringArray(input.importantKeywords, "importantKeywords", 50),
          ...(typeof input.autoMarkReadOnList === "boolean"
            ? { autoMarkReadOnList: input.autoMarkReadOnList }
            : {})
        });
    });
    handleDesktopIpc("backend:runEmailMonitorNow", () =>
      requestBackend("/api/v1/email/monitor/run-now", "POST", {}, randomUUID()));
    handleDesktopIpc("backend:listMcpServers", () =>
      requestBackend("/api/v1/mcp/servers", "GET"));
    handleDesktopIpc("backend:listSkills", () =>
      requestBackend("/api/v1/skills", "GET"));
    handleDesktopIpc("backend:createSkill", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/skills", "POST", {
        slug: requiredString(input.slug, "slug", 64),
        title: requiredString(input.title, "title", 120),
        description: typeof input.description === "string" ? input.description : "",
        instructionsMarkdown: typeof input.instructionsMarkdown === "string" ? input.instructionsMarkdown : "",
        runtimeKind: typeof input.runtimeKind === "string" ? input.runtimeKind : "none",
        scriptContent: typeof input.scriptContent === "string" ? input.scriptContent : null,
        requiredSecrets: optionalStringArray(input.requiredSecrets, "requiredSecrets", 20),
        trustMode: typeof input.trustMode === "string" ? input.trustMode : "requireApproval",
        enabled: typeof input.enabled === "boolean" ? input.enabled : true
      });
    });
    handleDesktopIpc("backend:updateSkill", (_event, value: unknown) => {
      const input = requiredBody(value);
      const skillId = requiredUuid(input.skillId, "skillId");
      return requestBackend(`/api/v1/skills/${encodeURIComponent(skillId)}`, "PUT", {
        slug: requiredString(input.slug, "slug", 64),
        title: requiredString(input.title, "title", 120),
        description: typeof input.description === "string" ? input.description : "",
        instructionsMarkdown: typeof input.instructionsMarkdown === "string" ? input.instructionsMarkdown : "",
        runtimeKind: typeof input.runtimeKind === "string" ? input.runtimeKind : "none",
        scriptContent: typeof input.scriptContent === "string" ? input.scriptContent : null,
        requiredSecrets: optionalStringArray(input.requiredSecrets, "requiredSecrets", 20),
        trustMode: typeof input.trustMode === "string" ? input.trustMode : "requireApproval",
        enabled: typeof input.enabled === "boolean" ? input.enabled : true
      });
    });
    handleDesktopIpc("backend:deleteSkill", (_event, value: unknown) => {
      const input = requiredBody(value);
      const skillId = requiredUuid(input.skillId, "skillId");
      return requestBackend(`/api/v1/skills/${encodeURIComponent(skillId)}`, "DELETE");
    });
    handleDesktopIpc("backend:runSkill", (_event, value: unknown) => {
      const input = requiredBody(value);
      const skillId = requiredUuid(input.skillId, "skillId");
      return requestBackend(`/api/v1/skills/${encodeURIComponent(skillId)}/run`, "POST", {
        argumentsJson: typeof input.argumentsJson === "string" ? input.argumentsJson : null,
        workingDirectory: typeof input.workingDirectory === "string" ? input.workingDirectory : null
      });
    });
    handleDesktopIpc("backend:listSecrets", () =>
      requestBackend("/api/v1/secrets", "GET"));
    handleDesktopIpc("backend:upsertSecret", (_event, value: unknown) => {
      const input = requiredBody(value);
      const name = requiredString(input.name, "name", 64);
      return requestBackend(`/api/v1/secrets/${encodeURIComponent(name)}`, "PUT", {
        value: requiredString(input.value, "value", 16_384),
        description: typeof input.description === "string" ? input.description : null
      });
    });
    handleDesktopIpc("backend:deleteSecret", (_event, value: unknown) => {
      const input = requiredBody(value);
      const name = requiredString(input.name, "name", 64);
      return requestBackend(`/api/v1/secrets/${encodeURIComponent(name)}`, "DELETE");
    });
    handleDesktopIpc("backend:createMcpServer", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/mcp/servers", "POST", {
        name: requiredString(input.name, "name"),
        transport: requiredString(input.transport, "transport"),
        enabled: typeof input.enabled === "boolean" ? input.enabled : true,
        command: typeof input.command === "string" ? input.command : null,
        args: optionalStringArray(input.args, "args", 50),
        env: input.env && typeof input.env === "object" && !Array.isArray(input.env) ? input.env : null,
        endpointUrl: typeof input.endpointUrl === "string" ? input.endpointUrl : null,
        headers: input.headers && typeof input.headers === "object" && !Array.isArray(input.headers) ? input.headers : null,
        toolPolicy: typeof input.toolPolicy === "string" ? input.toolPolicy : "readOnlyAutoApprove",
        timeoutSeconds: typeof input.timeoutSeconds === "number" ? input.timeoutSeconds : 30
      });
    });
    handleDesktopIpc("backend:updateMcpServer", (_event, value: unknown) => {
      const input = requiredBody(value);
      const serverId = requiredString(input.serverId, "serverId");
      return requestBackend(`/api/v1/mcp/servers/${encodeURIComponent(serverId)}`, "PUT", {
        name: requiredString(input.name, "name"),
        transport: requiredString(input.transport, "transport"),
        enabled: typeof input.enabled === "boolean" ? input.enabled : true,
        command: typeof input.command === "string" ? input.command : null,
        args: optionalStringArray(input.args, "args", 50),
        env: input.env && typeof input.env === "object" && !Array.isArray(input.env) ? input.env : null,
        endpointUrl: typeof input.endpointUrl === "string" ? input.endpointUrl : null,
        headers: input.headers && typeof input.headers === "object" && !Array.isArray(input.headers) ? input.headers : null,
        toolPolicy: typeof input.toolPolicy === "string" ? input.toolPolicy : "readOnlyAutoApprove",
        timeoutSeconds: typeof input.timeoutSeconds === "number" ? input.timeoutSeconds : 30
      });
    });
    handleDesktopIpc("backend:deleteMcpServer", (_event, value: unknown) => {
      const input = requiredBody(value);
      const serverId = requiredString(input.serverId, "serverId");
      return requestBackend(`/api/v1/mcp/servers/${encodeURIComponent(serverId)}`, "DELETE");
    });
    handleDesktopIpc("backend:testMcpServer", (_event, value: unknown) => {
      const input = requiredBody(value);
      const serverId = requiredString(input.serverId, "serverId");
      return requestBackend(`/api/v1/mcp/servers/${encodeURIComponent(serverId)}/test`, "POST", {});
    });
    handleDesktopIpc("backend:listExternalActions", () =>
      requestBackend("/api/v1/actions?status=pending", "GET"));
    handleDesktopIpc("backend:approveExternalAction", (_event, value: unknown) => {
      const input = requiredBody(value);
      const actionId = requiredString(input.actionId, "actionId");
      const trustSkill = typeof input.trustSkill === "boolean" ? input.trustSkill : false;
      return requestBackend(`/api/v1/actions/${encodeURIComponent(actionId)}/approve`, "POST", { trustSkill });
    });
    handleDesktopIpc("backend:rejectExternalAction", (_event, value: unknown) => {
      const input = requiredBody(value);
      const actionId = requiredString(input.actionId, "actionId");
      return requestBackend(`/api/v1/actions/${encodeURIComponent(actionId)}/reject`, "POST", {});
    });
    handleDesktopIpc("backend:listRoutines", () =>
      requestBackend("/api/v1/routines", "GET"));
    handleDesktopIpc("backend:createRoutine", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/routines", "POST", {
        name: requiredString(input.name, "name"),
        actionKind: requiredString(input.actionKind, "actionKind"),
        scheduleKind: requiredString(input.scheduleKind, "scheduleKind"),
        prompt: typeof input.prompt === "string" ? input.prompt : null,
        hourOfDay: typeof input.hourOfDay === "number" ? input.hourOfDay : 9,
        minuteOfHour: typeof input.minuteOfHour === "number" ? input.minuteOfHour : 0,
        dayOfWeek: typeof input.dayOfWeek === "number" ? input.dayOfWeek : null,
        intervalMinutes: typeof input.intervalMinutes === "number" ? input.intervalMinutes : null,
        enabled: typeof input.enabled === "boolean" ? input.enabled : true,
        skillId: typeof input.skillId === "string" && input.skillId ? input.skillId : null,
        skillSlug: typeof input.skillSlug === "string" && input.skillSlug ? input.skillSlug : null,
        skillArgumentsJson: typeof input.skillArgumentsJson === "string" ? input.skillArgumentsJson : null
      });
    });
    handleDesktopIpc("backend:updateRoutine", (_event, value: unknown) => {
      const input = requiredBody(value);
      const routineId = requiredString(input.routineId, "routineId");
      return requestBackend(`/api/v1/routines/${encodeURIComponent(routineId)}`, "PUT", {
        name: requiredString(input.name, "name"),
        actionKind: requiredString(input.actionKind, "actionKind"),
        scheduleKind: requiredString(input.scheduleKind, "scheduleKind"),
        prompt: typeof input.prompt === "string" ? input.prompt : null,
        hourOfDay: typeof input.hourOfDay === "number" ? input.hourOfDay : 9,
        minuteOfHour: typeof input.minuteOfHour === "number" ? input.minuteOfHour : 0,
        dayOfWeek: typeof input.dayOfWeek === "number" ? input.dayOfWeek : null,
        intervalMinutes: typeof input.intervalMinutes === "number" ? input.intervalMinutes : null,
        enabled: typeof input.enabled === "boolean" ? input.enabled : true,
        skillId: typeof input.skillId === "string" && input.skillId ? input.skillId : null,
        skillSlug: typeof input.skillSlug === "string" && input.skillSlug ? input.skillSlug : null,
        skillArgumentsJson: typeof input.skillArgumentsJson === "string" ? input.skillArgumentsJson : null
      });
    });
    handleDesktopIpc("backend:deleteRoutine", (_event, value: unknown) => {
      const input = requiredBody(value);
      const routineId = requiredString(input.routineId, "routineId");
      return requestBackend(`/api/v1/routines/${encodeURIComponent(routineId)}`, "DELETE");
    });
    handleDesktopIpc("backend:runRoutineNow", (_event, value: unknown) => {
      const input = requiredBody(value);
      const routineId = requiredString(input.routineId, "routineId");
      return requestBackend(`/api/v1/routines/${encodeURIComponent(routineId)}/run-now`, "POST", {});
    });
    handleDesktopIpc("backend:listMemoryFacts", (_event, value: unknown) => {
      const input = value && typeof value === "object" ? value as Record<string, unknown> : {};
      const query = typeof input.query === "string" && input.query.trim().length > 0
        ? `?query=${encodeURIComponent(input.query.trim())}`
        : "";
      return requestBackend(`/api/v1/memory-facts${query}`, "GET");
    });
    handleDesktopIpc("backend:retractMemoryFact", (_event, value: unknown) => {
      const input = requiredBody(value);
      const memoryId = requiredString(input.memoryId, "memoryId");
      return requestBackend(`/api/v1/memory-facts/${encodeURIComponent(memoryId)}/retract`, "POST", {}, randomUUID());
    });
    handleDesktopIpc("backend:getKnowledgeStatus", () =>
      requestBackend("/api/v1/knowledge/status", "GET"));
    handleDesktopIpc("backend:reindexKnowledge", () =>
      requestBackend("/api/v1/knowledge/reindex", "POST", {}));
    handleDesktopIpc("backend:searchKnowledge", (_event, value: unknown) => {
      const input = requiredBody(value);
      const query = requiredString(input.query, "query");
      return requestBackend("/api/v1/knowledge/search", "POST", {
        query,
        topK: typeof input.topK === "number" ? input.topK : null,
        sourceKind: typeof input.sourceKind === "string" && input.sourceKind.trim() ? input.sourceKind.trim() : null,
        tag: typeof input.tag === "string" && input.tag.trim() ? input.tag.trim() : null
      });
    });
    handleDesktopIpc("backend:listKnowledgeDocuments", (_event, value: unknown) => {
      const input = value && typeof value === "object" ? value as Record<string, unknown> : {};
      const params = new URLSearchParams();
      if (typeof input.sourceKind === "string" && input.sourceKind.trim()) {
        params.set("sourceKind", input.sourceKind.trim());
      }
      if (typeof input.tag === "string" && input.tag.trim()) {
        params.set("tag", input.tag.trim());
      }
      if (typeof input.limit === "number" && input.limit > 0) {
        params.set("limit", String(Math.floor(input.limit)));
      }
      const qs = params.toString();
      return requestBackend(`/api/v1/knowledge/documents${qs ? `?${qs}` : ""}`, "GET");
    });
    handleDesktopIpc("backend:getKnowledgeDocument", (_event, value: unknown) => {
      const input = requiredBody(value);
      const documentId = requiredString(input.documentId, "documentId");
      return requestBackend(`/api/v1/knowledge/documents/${encodeURIComponent(documentId)}`, "GET");
    });
    handleDesktopIpc("backend:createKnowledgeNote", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/knowledge/notes", "POST", {
        title: requiredString(input.title, "title"),
        content: requiredString(input.content, "content"),
        tags: Array.isArray(input.tags) ? input.tags.filter((t): t is string => typeof t === "string") : []
      });
    });
    handleDesktopIpc("backend:updateKnowledgeNote", (_event, value: unknown) => {
      const input = requiredBody(value);
      const documentId = requiredString(input.documentId, "documentId");
      return requestBackend(`/api/v1/knowledge/notes/${encodeURIComponent(documentId)}`, "PUT", {
        title: requiredString(input.title, "title"),
        content: requiredString(input.content, "content"),
        tags: Array.isArray(input.tags) ? input.tags.filter((t): t is string => typeof t === "string") : []
      });
    });
    handleDesktopIpc("backend:uploadKnowledgeDocument", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/knowledge/documents/upload", "POST", {
        fileName: requiredString(input.fileName, "fileName"),
        contentType: requiredString(input.contentType, "contentType"),
        base64Data: requiredString(input.base64Data, "base64Data"),
        title: typeof input.title === "string" && input.title.trim() ? input.title.trim() : null,
        tags: Array.isArray(input.tags) ? input.tags.filter((t): t is string => typeof t === "string") : []
      });
    });
    handleDesktopIpc("backend:ingestAttachmentToKnowledge", (_event, value: unknown) => {
      const input = requiredBody(value);
      const attachmentId = requiredString(input.attachmentId, "attachmentId");
      return requestBackend(`/api/v1/knowledge/attachments/${encodeURIComponent(attachmentId)}/ingest`, "POST", {
        title: typeof input.title === "string" && input.title.trim() ? input.title.trim() : null,
        tags: Array.isArray(input.tags) ? input.tags.filter((t): t is string => typeof t === "string") : []
      });
    });
    handleDesktopIpc("backend:deleteKnowledgeDocument", (_event, value: unknown) => {
      const input = requiredBody(value);
      const documentId = requiredString(input.documentId, "documentId");
      return requestBackend(`/api/v1/knowledge/documents/${encodeURIComponent(documentId)}`, "DELETE");
    });
    handleDesktopIpc("backend:listKnowledgeFolders", () =>
      requestBackend("/api/v1/knowledge/folders", "GET"));
    handleDesktopIpc("backend:createKnowledgeFolder", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/knowledge/folders", "POST", {
        name: requiredString(input.name, "name"),
        rootPath: requiredString(input.rootPath, "rootPath"),
        includeExtensions: Array.isArray(input.includeExtensions)
          ? input.includeExtensions.filter((e): e is string => typeof e === "string")
          : null,
        enabled: typeof input.enabled === "boolean" ? input.enabled : true,
        autoSyncIntervalMinutes: typeof input.autoSyncIntervalMinutes === "number" ? input.autoSyncIntervalMinutes : 30
      });
    });
    handleDesktopIpc("backend:updateKnowledgeFolder", (_event, value: unknown) => {
      const input = requiredBody(value);
      const sourceId = requiredString(input.sourceId, "sourceId");
      return requestBackend(`/api/v1/knowledge/folders/${encodeURIComponent(sourceId)}`, "PUT", {
        name: requiredString(input.name, "name"),
        rootPath: requiredString(input.rootPath, "rootPath"),
        includeExtensions: Array.isArray(input.includeExtensions)
          ? input.includeExtensions.filter((e): e is string => typeof e === "string")
          : null,
        enabled: typeof input.enabled === "boolean" ? input.enabled : true,
        autoSyncIntervalMinutes: typeof input.autoSyncIntervalMinutes === "number" ? input.autoSyncIntervalMinutes : 30
      });
    });
    handleDesktopIpc("backend:deleteKnowledgeFolder", (_event, value: unknown) => {
      const input = requiredBody(value);
      const sourceId = requiredString(input.sourceId, "sourceId");
      return requestBackend(`/api/v1/knowledge/folders/${encodeURIComponent(sourceId)}`, "DELETE");
    });
    handleDesktopIpc("backend:syncKnowledgeFolder", (_event, value: unknown) => {
      const input = requiredBody(value);
      const sourceId = requiredString(input.sourceId, "sourceId");
      return requestBackend(`/api/v1/knowledge/folders/${encodeURIComponent(sourceId)}/sync`, "POST", {});
    });
    handleDesktopIpc("desktop:readClipboardText", async () => {
      const raw = await clipboard.readText();
      const text = typeof raw === "string" ? raw : "";
      return { text: text.length > 20_000 ? text.slice(0, 20_000) : text };
    });
    handleDesktopIpc("desktop:readClipboardPayload", () =>
      readClipboardPayload({
        readImage: () => {
          const reader = clipboard as unknown as { readImage?: () => Electron.NativeImage };
          return typeof reader.readImage === "function"
            ? reader.readImage()
            : nativeImage.createEmpty();
        },
        readText: () => clipboard.readText()
      }));
    handleDesktopIpc("desktop:listCaptureSources", () =>
      listDesktopCaptureSources(desktopCapturer, getScreenPermissionStatus()));
    handleDesktopIpc("desktop:captureScreen", (_event, value: unknown) => {
      const input = value && typeof value === "object" && !Array.isArray(value)
        ? value as Record<string, unknown>
        : {};
      const sourceId = typeof input.sourceId === "string" && input.sourceId.trim().length > 0
        ? input.sourceId.trim()
        : undefined;
      const hideWindow = typeof input.hideWindow === "boolean" ? input.hideWindow : true;
      return performScreenCapture({ sourceId, hideWindow });
    });
    handleDesktopIpc("desktop:openScreenRecordingSettings", async () => {
      if (process.platform === "darwin") {
        await shell.openExternal("x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture");
      }
      return { opened: process.platform === "darwin" };
    });
    handleDesktopIpc("desktop:getShortcuts", async (): Promise<DesktopShortcutStatus> => {
      const config = currentShortcutConfig ?? await shortcutStore!.get();
      currentShortcutConfig = config;
      return {
        config,
        registered: shortcutManager?.getRegistrationMap() ?? {
          toggleWindow: false,
          captureScreen: false,
          pasteClipboard: false
        },
        screenPermission: getScreenPermissionStatus()
      };
    });
    handleDesktopIpc("desktop:updateShortcuts", async (_event, value: unknown): Promise<DesktopShortcutStatus> => {
      const input = requiredBody(value);
      const saved = await shortcutStore!.set({
        enabled: Boolean(input.enabled),
        toggleWindow: requiredString(input.toggleWindow, "toggleWindow", 64),
        captureScreen: requiredString(input.captureScreen, "captureScreen", 64),
        pasteClipboard: requiredString(input.pasteClipboard, "pasteClipboard", 64)
      });
      currentShortcutConfig = saved;
      const registered = shortcutManager?.apply(saved) ?? {
        toggleWindow: false,
        captureScreen: false,
        pasteClipboard: false
      };
      return {
        config: saved,
        registered,
        screenPermission: getScreenPermissionStatus()
      };
    });
    handleDesktopIpc("backend:uploadAttachment", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/attachments", "POST", {
        fileName: requiredString(input.fileName, "fileName", 256),
        contentType: requiredString(input.contentType, "contentType", 128),
        base64Data: requiredString(input.base64Data, "base64Data", 20_000_000),
        conversationId: typeof input.conversationId === "string" && input.conversationId ? input.conversationId : null
      });
    });
    handleDesktopIpc("backend:deleteAttachment", (_event, value: unknown) => {
      const input = requiredBody(value);
      const attachmentId = requiredUuid(input.attachmentId, "attachmentId");
      return requestBackend(`/api/v1/attachments/${encodeURIComponent(attachmentId)}`, "DELETE");
    });
    handleDesktopIpc("backend:listProjectProfiles", () =>
      requestBackend("/api/v1/project-profiles", "GET"));
    handleDesktopIpc("backend:createProjectProfile", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend("/api/v1/project-profiles", "POST", {
        name: requiredString(input.name, "name", 64),
        rootPath: requiredString(input.rootPath, "rootPath", 1_000),
        description: typeof input.description === "string" ? input.description.slice(0, 500) : null,
        allowWriteFiles: input.allowWriteFiles === true,
        allowRunCommands: input.allowRunCommands === true,
        allowNetwork: input.allowNetwork === true,
        isDefault: input.isDefault === true
      });
    });
    handleDesktopIpc("backend:updateProjectProfile", (_event, value: unknown) => {
      const input = requiredBody(value);
      const profileId = requiredUuid(input.profileId, "profileId");
      return requestBackend(`/api/v1/project-profiles/${encodeURIComponent(profileId)}`, "PUT", {
        name: requiredString(input.name, "name", 64),
        rootPath: requiredString(input.rootPath, "rootPath", 1_000),
        description: typeof input.description === "string" ? input.description.slice(0, 500) : null,
        allowWriteFiles: input.allowWriteFiles === true,
        allowRunCommands: input.allowRunCommands === true,
        allowNetwork: input.allowNetwork === true,
        isDefault: input.isDefault === true
      });
    });
    handleDesktopIpc("backend:deleteProjectProfile", (_event, value: unknown) => {
      const input = requiredBody(value);
      const profileId = requiredUuid(input.profileId, "profileId");
      return requestBackend(`/api/v1/project-profiles/${encodeURIComponent(profileId)}`, "DELETE");
    });
    handleDesktopIpc("backend:createRealtimeClientSecret", (_event, value: unknown) => {
      if (isQuitting) {
        throw desktopActionFailure("terminal", "cancelled");
      }
      const input = requiredBody(value);
      return requestBackend(
        "/api/v1/realtime/client-secrets",
        "POST",
        {
          conversationId: requiredString(input.conversationId, "conversationId"),
          deviceId: requiredString(input.deviceId, "deviceId"),
          preferredVoice: typeof input.preferredVoice === "string" ? input.preferredVoice.slice(0, 100) : null
        },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:realtimeConnected", async (_event, value: unknown) => {
      if (isQuitting) {
        throw desktopActionFailure("terminal", "cancelled");
      }
      const input = requiredBody(value);
      const sessionId = requiredUuid(input.sessionId, "sessionId");
      const externalSessionId = requiredString(input.externalSessionId, "externalSessionId");
      const idempotencyKey = requiredString(input.idempotencyKey, "idempotencyKey");
      const connectionIntent: DesktopPendingConnectionIntent = {
        sessionId,
        externalSessionId,
        idempotencyKey,
        ...(backendBearer === undefined ? {} : { bearer: backendBearer })
      };
      let compensationSucceeded = false;
      const operation = Promise.resolve().then(async () => {
        if (isQuitting) {
          throw desktopActionFailure("terminal", "cancelled");
        }
        const response = await requestBackend(
          `/api/v1/realtime/sessions/${encodeURIComponent(sessionId)}/connected`,
          "POST",
          { externalSessionId },
          idempotencyKey);
        if (realtimeSessionRegistry.markConnected({
          sessionId,
          externalSessionId,
          ...(backendBearer ? { bearer: backendBearer } : {})
        })) {
          return response;
        }

        const pendingRecovery = realtimeSessionRegistry.getPendingConnectionRecovery(sessionId);
        if (pendingRecovery !== undefined) {
          try {
            await pendingRecovery;
            compensationSucceeded = true;
          } catch {
            if (!realtimeSessionRegistry.isTerminalCompleted(sessionId)) {
              await fallbackMainRealtimeSession({
                sessionId,
                externalSessionId,
                bearer: backendBearer,
                reason: "desktop-quit-main-fallback",
                status: "disconnected"
              });
              compensationSucceeded = true;
            }
          }
          throw desktopActionFailure("terminal", "cancelled");
        }
        if (realtimeSessionRegistry.isTerminalCompleted(sessionId)) {
          compensationSucceeded = true;
          throw desktopActionFailure("terminal", "cancelled");
        }

        // Quit may begin while the renderer is awaiting this acknowledgement.
        // Keep compensation inside the tracked operation so Main waits for
        // the one terminal update before allowing Electron to quit.
        await fallbackMainRealtimeSession({
          sessionId,
          externalSessionId,
          bearer: backendBearer,
          reason: "desktop-quit-main-fallback",
          status: "disconnected"
        });
        compensationSucceeded = true;
        throw desktopActionFailure("terminal", "cancelled");
      });
      realtimeSessionRegistry.trackPendingConnection(operation.then(
        () => true,
        () => compensationSucceeded), connectionIntent);
      return await operation;
    });
    handleDesktopIpc("backend:realtimeEnded", async (_event, value: unknown) => {
      const input = requiredBody(value);
      const status = input.status;
      if (status !== "rotated" && status !== "disconnected" && status !== "failed") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const sessionId = requiredUuid(input.sessionId, "sessionId");
      const reason = requiredString(input.reason, "reason", 500);
      const idempotencyKey = requiredString(input.idempotencyKey, "idempotencyKey");
      return await realtimeSessionRegistry.runPendingTerminal(sessionId, async () => {
        const response = await requestBackend(
          `/api/v1/realtime/sessions/${encodeURIComponent(sessionId)}/ended`,
          "POST",
          { reason, status },
          idempotencyKey);
        realtimeSessionRegistry.markEnded(sessionId);
        return response;
      }, { idempotencyKey, intent: { reason, status } });
    });
    handleDesktopIpc("backend:ingestRealtimeEvents", (_event, value: unknown) => {
      const input = requiredBody(value);
      if (!Array.isArray(input.events) || input.events.length < 1 || input.events.length > 100) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return requestBackend(
        `/api/v1/conversations/${encodeURIComponent(requiredString(input.conversationId, "conversationId"))}/realtime-events:ingest`,
        "POST",
        { version: 1, events: input.events },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:delegateTask", async (_event, value: unknown) => {
      const input = requiredBody(value);
      const requiredCapabilities = requiredStringArray(input.requiredCapabilities, "requiredCapabilities", 20);
      const sourceMessageIds = requiredUuidArray(input.sourceMessageIds, "sourceMessageIds");
      const preferredDeviceId = input.preferredDeviceId === null || input.preferredDeviceId === undefined
        ? null
        : requiredString(input.preferredDeviceId, "preferredDeviceId");
      const expectedOutput = input.expectedOutput === null || input.expectedOutput === undefined
        ? null
        : requiredString(input.expectedOutput, "expectedOutput", 100_000);
      const logicalId = randomUUID();
      await phase9bLiveBudget?.reserve(
        "delegationAttempts",
        logicalId,
        `desktop-delegation:${logicalId}`);
      return requestBackend(
        taskApiPath,
        "POST",
        {
          conversationId: requiredString(input.conversationId, "conversationId"),
          goal: requiredString(input.goal, "goal", 100_000),
          expectedOutput,
          requiredCapabilities,
          preferredDeviceId,
          sourceMessageIds,
          attachmentRefs: requiredStringArray(input.attachmentRefs, "attachmentRefs", 100),
          capabilityEnvelope: optionalCapabilityEnvelope(input.capabilityEnvelope)
        },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:getTaskStatus", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend(
        `${taskApiPath}/${encodeURIComponent(requiredString(input.taskId, "taskId"))}`,
        "GET");
    });
    handleDesktopIpc("backend:submitTaskUserInput", (_event, value: unknown) => {
      const input = requiredBody(value);
      const taskId = requiredString(input.taskId, "taskId");
      if (!isUuid(taskId)) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const executionId = optionalString(input.executionId, "executionId");
      if (executionId !== undefined && !isUuid(executionId)) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const requestIdIsString = input.requestIdIsString === undefined
        ? true
        : input.requestIdIsString;
      if (typeof requestIdIsString !== "boolean") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return requestBackend(
        `${taskApiPath}/${encodeURIComponent(taskId)}/user-input`,
        "POST",
        {
          requestId: requiredString(input.requestId, "requestId", 200),
          executionId,
          requestIdIsString,
          answers: boundedUserInputAnswers(input.answers)
        },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:cancelTask", (_event, value: unknown) => {
      const input = requiredBody(value);
      return requestBackend(
        `${taskApiPath}/${encodeURIComponent(requiredString(input.taskId, "taskId"))}/cancel`,
        "POST",
        {},
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:rememberFact", (_event, value: unknown) => {
      const input = requiredBody(value);
      const sourceMessageId = requiredString(input.sourceMessageId, "sourceMessageId");
      if (!isUuid(sourceMessageId)) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      if (typeof input.sensitive !== "boolean") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return requestBackend(
        memoryFactApiPath,
        "POST",
        {
          key: requiredString(input.key, "key"),
          value: requiredString(input.value, "value", 20_000),
          sourceMessageId,
          sensitive: input.sensitive
        },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:getTasks", (_event, value: unknown) => {
      const input = requiredBody(value);
      const conversationId = optionalString(input.conversationId, "conversationId");
      const cursor = optionalString(input.cursor, "cursor");
      const status = optionalString(input.status, "status");
      if (status && !nonTerminalTaskStatuses.has(status)) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const query = new URLSearchParams({ limit: "100" });
      if (conversationId) {
        query.set("conversationId", conversationId);
      }
      if (cursor) {
        query.set("cursor", cursor);
      }
      if (status) {
        query.set("status", status);
      }
      const suffix = query.toString();
      return requestBackend(`${taskApiPath}${suffix ? `?${suffix}` : ""}`, "GET");
    });
    handleDesktopIpc("backend:getNotifications", (_event, value: unknown) => {
      const input = requiredBody(value);
      const conversationId = optionalString(input.conversationId, "conversationId");
      const query = new URLSearchParams({ status: "unread" });
      if (conversationId) {
        query.set("conversationId", conversationId);
      }
      return requestBackend(`${notificationApiPath}?${query.toString()}`, "GET");
    });
    for (const action of ["delivered", "read", "dismiss"] as const) {
      handleDesktopIpc(`backend:${action}Notification`, (_event, value: unknown) => {
        const input = requiredBody(value);
        return requestBackend(
          `${notificationApiPath}/${encodeURIComponent(requiredString(input.notificationId, "notificationId"))}/${action}`,
          "POST",
          {},
          requiredString(input.idempotencyKey, "idempotencyKey"));
      });
    }
    handleDesktopIpc("backend:applyNotificationAction", (_event, value: unknown) => {
      const input = requiredBody(value);
      const actionId = requiredString(input.actionId, "actionId");
      if (actionId !== "acknowledge") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return requestBackend(
        `${notificationApiPath}/${encodeURIComponent(requiredString(input.notificationId, "notificationId"))}/actions/${actionId}`,
        "POST",
        {},
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    handleDesktopIpc("backend:getApprovals", () =>
      requestBackend(`${approvalApiPath}?status=pending`, "GET"));
    handleDesktopIpc("backend:decideApproval", (_event, value: unknown) => {
      const input = requiredBody(value);
      const approvalId = requiredString(input.approvalId, "approvalId");
      if (!isUuid(approvalId)) {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const decision = input.decision;
      if (decision !== "approve" && decision !== "deny") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      const scope = input.scope;
      if (scope !== "once" && scope !== "taskSession") {
        throw desktopActionFailure("terminal", "invalid_input");
      }
      return requestBackend(
        `${approvalApiPath}/${encodeURIComponent(approvalId)}/decision`,
        "POST",
        {
          decision,
          scope,
          clientRequestId: requiredString(input.clientRequestId, "clientRequestId")
        },
        requiredString(input.idempotencyKey, "idempotencyKey"));
    });
    if (bundledApiExecutable) {
      const startup = await bundledBackendManager.ensureStarted({
        backendBaseUrl,
        bearerToken: backendBearer,
        executablePath: bundledApiExecutable,
        dataDir: resolveBackendDataDirectory({
          userDataDir: app.getPath("userData"),
          homeDir: homedir()
        })
      });
      if (startup.status === "failed") {
        backendConnectionState = {
          state: "disconnected",
          revision: backendConnectionState.revision + 1,
          ...(startup.detail ? { error: startup.detail } : {})
        };
      }
    }
    rendererEntryUrl = getRendererEntryUrl(app.isPackaged, process.env.JARVIS_DEV_SERVER_URL);
    const window = ensureMainWindow();
    createTray();
    shortcutStore = new DesktopShortcutStore(app.getPath("userData"));
    shortcutManager = new DesktopShortcutManager(globalShortcut, {
      toggleWindow: () => toggleMainWindowQuickly(),
      captureScreen: () => {
        void triggerShortcutCapture();
      },
      pasteClipboard: () => triggerShortcutPaste()
    });
    currentShortcutConfig = await shortcutStore.get();
    shortcutManager.apply(currentShortcutConfig);
    if (window) {
      void writeDesktopSmokeMarker(window);
    }
  });
}

app.on("second-instance", () => {
  ensureMainWindow();
});

app.on("activate", () => {
  ensureMainWindow();
});

app.on("before-quit", event => {
  if (shutdownCoordinator.canContinueQuit) {
    isQuitting = true;
    return;
  }
  shutdownCoordinator.requestQuit(event);
});

app.on("will-quit", () => {
  shortcutManager?.dispose();
  void bundledBackendManager.stop();
});
