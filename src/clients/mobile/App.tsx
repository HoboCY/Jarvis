import { useEffect, useMemo, useRef, useState } from "react";
import { AppState, Button, Linking, Platform, SafeAreaView, ScrollView, StyleSheet, Text, TextInput, View } from "react-native";
import { RealtimeSession } from "@openai/agents-realtime";
import { createVoicePlaybackAgent, voiceInputConfig, type VoiceTurnBackend, type VoiceTurnReceipt } from "@jarvis/realtime-agent";
import { MobileApiError, MobileApiSession, normalizeMobileApiBaseUrl } from "./src/session/MobileApiSession";
import { KeychainMobileApiBaseUrlStore, KeychainMobileCredentialStore, type MobileApiBaseUrlStore } from "./src/session/keychainCredentialStore";
import { MobileConversationController } from "./src/conversation/MobileConversationController";
import {
  MobileTaskNotificationFeed,
  notificationActionsFrom,
  type MobileFeedEntity
} from "./src/feed/MobileTaskNotificationFeed";
import { MobileLogoutCoordinator } from "./src/session/MobileLogoutCoordinator";
import { MobileSignalRConnection, createProductionMobileSignalRConnection } from "./src/realtime/MobileSignalRConnection";
import { MobileRealtimeConversationBridge } from "./src/realtime/MobileRealtimeConversationBridge";
import { ReactNativeWebRTCTransport } from "./src/realtime/ReactNativeWebRTCTransport";
import { createReactNativeWebRTCBoundary } from "./src/realtime/reactNativeBoundary";
import { MobileAudioRoute, type AudioRoute } from "./src/audio/MobileAudioRoute";
import { createReactNativeAudioRouteBoundary } from "./src/audio/reactNativeAudioRoute";
import { MobileLifecycleController, type MobileAppStateSource, type MobileLifecycleRuntime } from "./src/lifecycle/MobileLifecycleController";
import { VoiceSessionCoordinator, type VoiceSessionAttempt } from "./src/voice/VoiceSessionCoordinator";
import { buildMobileRealtimeBootstrapRequest, buildMobileTaskRequest } from "./src/app/MobileRequestBuilders";
import {
  formatMobileActionPreview,
  MobileWorkspacePanelsClient,
  type MobileExternalActionItem,
  type MobileReminderItem,
  type MobileRoutineItem,
  type MobileUploadedAttachment
} from "./src/app/MobileWorkspacePanels";
import { createMobileIdempotencyKey } from "./src/platform/mobileUuid";

const configuredApiBaseUrl = globalThis.__JARVIS_API_BASE_URL__?.trim() ?? "";
const unconfiguredApiBaseUrl = "https://configure.invalid";

type MobileServices = {
  session: MobileApiSession;
  feed: MobileTaskNotificationFeed;
  panels: MobileWorkspacePanelsClient;
  signalR: MobileSignalRConnection;
  audio: MobileAudioRoute;
  conversation: MobileConversationController;
  voice: VoiceSessionCoordinator;
  lifecycle: MobileLifecycleController;
  endpointStore: MobileApiBaseUrlStore;
  configureBaseUrl: (value: string) => string;
  muteVoice: (muted: boolean) => void;
  interruptVoice: () => void;
  registerVoiceSession: (session: RealtimeSession, realtimeSessionId: string, turns: VoiceTurnBackend, attempt?: VoiceSessionAttempt) => Promise<void>;
  stopVoice: () => Promise<void>;
  logout: () => Promise<void>;
};

type MobileSafeDevice = { deviceId: string; name?: string; status: string; platform?: string };
type MobileVoiceReply = { conversationId: string; sessionId: string; text: string; receipt: VoiceTurnReceipt };
type MobileMessage = { id: string; conversationId: string; realtimeSessionId: string | null; role: string; text: string | null; status: string };

type MobileEmailAccount = {
  provider: "outlook" | "gmail";
  connected: boolean;
  oAuthReady?: boolean;
  oauthReady?: boolean;
  displayAddress: string | null;
  detail: string | null;
};

function createServices(): MobileServices {
  const session = new MobileApiSession({
    baseUrl: configuredApiBaseUrl || unconfiguredApiBaseUrl,
    credentials: new KeychainMobileCredentialStore()
  });
  const feed = new MobileTaskNotificationFeed({
    listTasks: async query => session.getJson<{ items: MobileFeedEntity[]; nextCursor: string | null }>(
      buildQueryPath("/api/v1/tasks", query)),
    listUnreadNotifications: async () => (await session.getJson<{ items: MobileFeedEntity[] }>("/api/v1/notifications?status=unread")).items,
    listPendingApprovals: async () => (await session.getJson<{ items: MobileFeedEntity[] }>("/api/v1/approvals?status=pending")).items,
    updateNotification: async (notificationId, action, idempotencyKey) => {
      return session.postJson<MobileFeedEntity>(`/api/v1/notifications/${encodeURIComponent(notificationId)}/${action}`, {}, idempotencyKey);
    },
    applyNotificationAction: (notificationId, actionId, idempotencyKey) => session.postJson<MobileFeedEntity>(
      `/api/v1/notifications/${encodeURIComponent(notificationId)}/actions/${encodeURIComponent(actionId)}`,
      {},
      idempotencyKey),
    decideApproval: (approvalId, decision, scope, idempotencyKey) => session.postJson<MobileFeedEntity>(
      `/api/v1/approvals/${encodeURIComponent(approvalId)}/decision`,
      { decision, scope, clientRequestId: idempotencyKey },
      idempotencyKey)
  });
  const panels = new MobileWorkspacePanelsClient(
    session,
    () => createMobileIdempotencyKey("mobile-panel"));
  const signalR = createProductionMobileSignalRConnection(configuredApiBaseUrl || unconfiguredApiBaseUrl, session, feed);
  const audio = new MobileAudioRoute(createReactNativeAudioRouteBoundary());
  const voice = new VoiceSessionCoordinator(AppState.currentState === "active");
  const conversation = new MobileConversationController({
    createConversation: title => session.postJson(`/api/v1/conversations`, { title: title ?? null }, `mobile-conversation-${Date.now()}`),
    getConversation: conversationId => session.getJson(`/api/v1/conversations/${encodeURIComponent(conversationId)}`),
    sendTextTurn: (conversationId, request, idempotencyKey) => session.postJson(
      `/api/v1/conversations/${encodeURIComponent(conversationId)}/turns/text`, request, idempotencyKey)
  }, () => createMobileIdempotencyKey("mobile-text-turn"));
  const endpointStore = new KeychainMobileApiBaseUrlStore();
  let voiceBinding: { session: RealtimeSession; bridge: MobileRealtimeConversationBridge } | undefined;
  const registerVoiceSession = async (
    voiceSession: RealtimeSession,
    realtimeSessionId: string,
    turns: VoiceTurnBackend,
    attempt?: VoiceSessionAttempt
  ): Promise<void> => {
    const bridge = new MobileRealtimeConversationBridge(
      realtimeSessionId,
      {
        voiceTurns: turns,
        markConnected: input => session.postJson(
          `/api/v1/realtime/sessions/${encodeURIComponent(input.sessionId)}/connected`,
          { externalSessionId: input.externalSessionId },
          input.idempotencyKey),
        markEnded: input => session.postJson(
          `/api/v1/realtime/sessions/${encodeURIComponent(input.sessionId)}/ended`,
          { reason: input.reason, status: input.status },
          input.idempotencyKey)
      });
    attempt?.adopt(() => bridge.close("mobile-startup-cancelled", "failed"));
    try {
      await bridge.connect(voiceSession);
      voiceBinding = { session: voiceSession, bridge };
    } catch (error) {
      await bridge.close("mobile-connect-failed", "failed").catch(() => undefined);
      throw error;
    }
  };
  const stopVoice = async (): Promise<void> => {
    const current = voiceBinding;
    voiceBinding = undefined;
    await current?.bridge.close();
    await audio.stop();
  };
  const stopAllVoice = async (): Promise<void> => {
    let firstError: unknown;
    try {
      await voice.stop();
    } catch (error) {
      firstError = error;
    }
    try {
      await stopVoice();
    } catch (error) {
      firstError ??= error;
    }
    if (firstError) {
      throw firstError;
    }
  };
  const logout = new MobileLogoutCoordinator({
    revoke: () => session.revoke(),
    stopVoice: stopAllVoice,
    disconnectSignalR: () => signalR.disconnect(),
    clearFeed: () => feed.clear(),
    clearCredentials: () => session.clearCredentials()
  });
  const appStateSource: MobileAppStateSource = {
    get state() {
      return mapAppState(AppState.currentState);
    },
    subscribe: listener => {
      const subscription = AppState.addEventListener("change", state => {
        const mapped = mapAppState(state);
        voice.setForeground(mapped === "active");
        listener(mapped);
      });
      return () => subscription.remove();
    }
  };
  const runtime: MobileLifecycleRuntime = {
    refreshAuth: () => session.refresh(),
    recoverHttpState: () => feed.refresh(),
    connectRealtime: async () => undefined,
    disconnectRealtime: stopAllVoice,
    connectSignalR: () => signalR.connect(),
    disconnectSignalR: () => signalR.disconnect(),
    stopAudio: () => audio.stop()
  };
  return {
    session,
    feed,
    panels,
    signalR,
    audio,
    conversation,
    voice,
    lifecycle: new MobileLifecycleController(appStateSource, runtime),
    endpointStore,
    configureBaseUrl: value => {
      session.setBaseUrl(value);
      // SignalR gets the session's normalized URL, never the raw input (query strings would break the Hub URL).
      signalR.setBaseUrl(session.apiBaseUrl);
      return session.apiBaseUrl;
    },
    muteVoice: muted => voiceBinding?.session.mute(muted),
    interruptVoice: () => voiceBinding?.session.interrupt(),
    registerVoiceSession,
    stopVoice,
    logout: () => logout.logout()
  };
}

function mapAppState(state: string | null | undefined): "active" | "inactive" | "background" | "unknown" {
  return state === "active" || state === "inactive" || state === "background" ? state : "unknown";
}

export default function App(): React.JSX.Element {
  const services = useMemo(createServices, []);
  const [pairingCode, setPairingCode] = useState("");
  const [apiBaseUrl, setApiBaseUrl] = useState(configuredApiBaseUrl);
  const [apiBaseUrlInput, setApiBaseUrlInput] = useState(configuredApiBaseUrl);
  const [endpointReady, setEndpointReady] = useState(Boolean(configuredApiBaseUrl));
  const [draft, setDraft] = useState("");
  const [status, setStatus] = useState("未配对");
  const [conversationId, setConversationId] = useState<string>();
  const [preferredDeviceId, setPreferredDeviceId] = useState<string>();
  const [desktopDevices, setDesktopDevices] = useState<MobileSafeDevice[]>([]);
  const [taskGoal, setTaskGoal] = useState("");
  const [taskAllowedRoot, setTaskAllowedRoot] = useState("");
  const [taskBusy, setTaskBusy] = useState(false);
  const [taskCount, setTaskCount] = useState(0);
  const [notificationCount, setNotificationCount] = useState(0);
  const [approvalCount, setApprovalCount] = useState(0);
  const preferredVoiceDevice = useRef(preferredDeviceId);
  preferredVoiceDevice.current = preferredDeviceId;
  const [voiceSessionId, setVoiceSessionId] = useState<string>();
  const voiceActive = Boolean(voiceSessionId);
  const [voiceMuted, setVoiceMuted] = useState(false);
  const [audioRoute, setAudioRoute] = useState<AudioRoute>(services.audio.outputRoute);
  const [audioPolicy, setAudioPolicy] = useState<"system" | "speaker">(services.audio.requestedOutputPolicy);
  const [emailAccounts, setEmailAccounts] = useState<MobileEmailAccount[]>([]);
  const [emailBusy, setEmailBusy] = useState(false);
  const [monitorEnabled, setMonitorEnabled] = useState(true);
  const [monitorIntervalMinutes, setMonitorIntervalMinutes] = useState(10);
  const [monitorUseAi, setMonitorUseAi] = useState(true);
  const [monitorSummary, setMonitorSummary] = useState<string>();
  const [voiceReplies, setVoiceReplies] = useState<MobileVoiceReply[]>([]);
  const [messages, setMessages] = useState<MobileMessage[]>([]);
  const conversationRefresh = useRef(0);
  const [lastTurnTiming, setLastTurnTiming] = useState<{ sentAtMs: number; repliedAtMs: number }>();
  const [pendingActions, setPendingActions] = useState<readonly MobileExternalActionItem[]>([]);
  const [expandedActionIds, setExpandedActionIds] = useState<ReadonlySet<string>>(() => new Set());
  const [routines, setRoutines] = useState<readonly MobileRoutineItem[]>([]);
  const [reminders, setReminders] = useState<readonly MobileReminderItem[]>([]);
  const [pendingAttachments, setPendingAttachments] = useState<readonly MobileUploadedAttachment[]>([]);
  const [panelsBusy, setPanelsBusy] = useState(false);
  const [, setFeedRevision] = useState(0);

  async function refreshWorkspacePanels(): Promise<void> {
    try {
      const [actionsList, routinesList, remindersList] = await Promise.all([
        services.panels.listPendingActions(),
        services.panels.listRoutines(),
        services.panels.listReminders()
      ]);
      setPendingActions(actionsList);
      setRoutines(routinesList);
      setReminders(remindersList);
    } catch {
      // Best-effort refresh when offline or unpaired.
    }
  }

  function syncFeedState(): void {
    setTaskCount(services.feed.tasks.length);
    setNotificationCount(services.feed.notifications.length);
    setApprovalCount(services.feed.approvals.length);
    setFeedRevision(value => value + 1);
  }

  async function refreshConversation(id: string): Promise<void> {
    const generation = ++conversationRefresh.current;
    try {
      const value = await services.session.getJson<{ messages: MobileMessage[] }>(`/api/v1/conversations/${encodeURIComponent(id)}`);
      // An older read must not overwrite a newer one.
      if (generation === conversationRefresh.current) setMessages(value.messages);
    } catch {
      // Best effort: the next reply update, typed turn or return to the foreground reads it again.
    }
  }

  async function loadDesktopDevices(): Promise<MobileSafeDevice[]> {
    const response = await services.session.getJson<{ items: MobileSafeDevice[] }>("/api/v1/devices?deviceType=desktop");
    const available = response.items.filter(device => device.status !== "disabled");
    setDesktopDevices(available);
    setPreferredDeviceId(current => current && available.some(device => device.deviceId === current)
      ? current
      : available[0]?.deviceId);
    return available;
  }

  async function refreshEmailAccounts(): Promise<void> {
    try {
      const response = await services.session.getJson<{ accounts: MobileEmailAccount[] }>("/api/v1/email/accounts");
      if (Array.isArray(response.accounts)) {
        setEmailAccounts(response.accounts);
      }
      const monitor = await services.session.getJson<{
        enabled: boolean;
        intervalMinutes: number;
        useAiClassification: boolean;
        lastSummary?: string | null;
      }>("/api/v1/email/monitor");
      setMonitorEnabled(monitor.enabled);
      setMonitorIntervalMinutes(monitor.intervalMinutes);
      setMonitorUseAi(monitor.useAiClassification);
      setMonitorSummary(monitor.lastSummary ?? undefined);
    } catch {
      // Unpaired or unreachable backend; keep current state cleanly.
    }
  }

  async function toggleEmailMonitor(): Promise<void> {
    setEmailBusy(true);
    try {
      const updated = await services.session.putJson<{
        enabled: boolean;
        intervalMinutes: number;
        useAiClassification: boolean;
        lastSummary?: string | null;
      }>("/api/v1/email/monitor", {
        enabled: !monitorEnabled,
        intervalMinutes: monitorIntervalMinutes,
        maxEmailsPerCheck: 15,
        useAiClassification: monitorUseAi
      });
      setMonitorEnabled(updated.enabled);
      setMonitorSummary(updated.lastSummary ?? undefined);
    } catch {
      setStatus("巡检设置更新失败");
    } finally {
      setEmailBusy(false);
    }
  }

  async function runEmailMonitorNow(): Promise<void> {
    setEmailBusy(true);
    try {
      const result = await services.session.postJson<{ summary?: string }>("/api/v1/email/monitor/run-now", {});
      if (result.summary) {
        setMonitorSummary(result.summary);
      }
      await services.feed.refresh();
      syncFeedState();
    } catch {
      setStatus("立即巡检失败");
    } finally {
      setEmailBusy(false);
    }
  }

  async function connectEmailAccount(provider: "outlook" | "gmail"): Promise<void> {
    setEmailBusy(true);
    try {
      const started = await services.session.postJson<{ authorizationUrl: string }>(
        `/api/v1/email/oauth/${encodeURIComponent(provider)}/start`,
        {},
        createMobileIdempotencyKey(`mobile-email-oauth-${provider}`));
      if (!started.authorizationUrl || !started.authorizationUrl.startsWith("https://")) {
        throw new Error("后端返回的邮箱授权地址无效。");
      }
      await Linking.openURL(started.authorizationUrl);
      setStatus(`已在浏览器打开 ${provider === "outlook" ? "Outlook" : "Gmail"} 授权页，完成后切回 Jarvis 即可自动刷新。`);
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "邮箱授权启动失败");
    } finally {
      setEmailBusy(false);
    }
  }

  async function disconnectEmailAccount(provider: "outlook" | "gmail"): Promise<void> {
    setEmailBusy(true);
    try {
      await services.session.deleteJson(`/api/v1/email/accounts/${encodeURIComponent(provider)}`);
      await refreshEmailAccounts();
      setStatus(`已断开 ${provider === "outlook" ? "Outlook" : "Gmail"} 邮箱连接。`);
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "断开邮箱失败");
    } finally {
      setEmailBusy(false);
    }
  }

  useEffect(() => {
    let effectActive = true;
    void (async () => {
      const storedBaseUrl = await services.endpointStore.load();
      const value = storedBaseUrl ?? configuredApiBaseUrl;
      if (!effectActive) {
        return;
      }
      if (!value) {
        setStatus("请先输入 Control Plane 地址。");
        return;
      }
      const normalized = services.configureBaseUrl(value);
      setApiBaseUrl(normalized);
      setApiBaseUrlInput(normalized);
      setEndpointReady(true);
      await services.lifecycle.start();
      if (!effectActive) {
        return;
      }
      try {
        await loadDesktopDevices();
        await refreshEmailAccounts();
      } catch {
        // A fresh install has no mobile session yet; pairing will establish it.
      }
      syncFeedState();
    })().catch(error => {
      if (effectActive) {
        setStatus(error instanceof Error ? error.message : "启动失败");
      }
    });
    return () => {
      effectActive = false;
      services.lifecycle.dispose();
    };
  }, [services]);

  // A new voice connection does not take over work accepted on an earlier connection.
  useEffect(() => {
    const pending = voiceReplies.filter(reply => reply.conversationId === conversationId && reply.sessionId !== voiceSessionId
      && (reply.receipt.status === "accepted" || reply.receipt.status === "delegated"));
    if (!pending.length) return;
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout>;
    const read = async (): Promise<void> => {
      if (AppState.currentState === "active") {
        const updates = new Map<string, VoiceTurnReceipt>();
        await Promise.allSettled(pending.map(async reply => {
          const path = `/api/v1/conversations/${encodeURIComponent(reply.conversationId)}/turns/voice/${reply.receipt.turnId}`;
          const receipt = await services.session.getJson<VoiceTurnReceipt>(path);
          if (receipt.status !== reply.receipt.status) updates.set(receipt.turnId, receipt);
        }));
        if (cancelled) return;
        if (updates.size) {
          setVoiceReplies(rows => rows.map(row => ({ ...row, receipt: updates.get(row.receipt.turnId) ?? row.receipt })));
          return;
        }
      }
      if (!cancelled) timer = setTimeout(() => void read(), 3000);
    };
    void read();
    return () => { cancelled = true; clearTimeout(timer); };
  }, [voiceSessionId, voiceReplies, conversationId, services]);

  useEffect(() => services.feed.subscribe(syncFeedState), [services]);

  // A reply changes after it was first shown when a delegated background task writes its result back into it.
  useEffect(() => services.signalR.onAssistantReplyUpdated(update => {
    if (services.conversation.shouldRefreshOn(update)) void refreshConversation(update.conversationId);
  }), [services]);

  useEffect(() => services.audio.onRouteChanged(setAudioRoute), [services]);

  useEffect(() => {
    const subscription = AppState.addEventListener("change", state => {
      services.voice.setForeground(state === "active");
      if (state === "active") {
        void refreshEmailAccounts();
        void refreshWorkspacePanels();
        // SignalR is foreground-only, so reply updates pushed while backgrounded were missed.
        const openConversationId = services.conversation.conversationId;
        if (openConversationId) void refreshConversation(openConversationId);
      } else {
        void services.stopVoice().catch(() => undefined);
        setVoiceSessionId(undefined);
        setVoiceMuted(false);
      }
    });
    return () => subscription.remove();
  }, [services]);

  async function saveApiBaseUrl(): Promise<void> {
    try {
      // Validate first; teardown still talks to the old URL so the old token never reaches the new host.
      const normalized = normalizeMobileApiBaseUrl(apiBaseUrlInput);
      await services.voice.stop();
      await services.stopVoice().catch(() => undefined);
      await services.signalR.disconnect();
      await services.session.clearCredentials();
      await services.endpointStore.save(normalized);
      services.configureBaseUrl(normalized);
      setApiBaseUrl(normalized);
      setApiBaseUrlInput(normalized);
      setConversationId(undefined);
      setVoiceReplies([]);
      setMessages([]);
      setLastTurnTiming(undefined);
      setVoiceSessionId(undefined);
      setVoiceMuted(false);
      setEndpointReady(true);
      setStatus("Control Plane 地址已保存，请重新配对。");
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "Control Plane 地址无效。");
    }
  }

  async function pair(): Promise<void> {
    if (!endpointReady || !apiBaseUrl) {
      setStatus("请先输入 Control Plane 地址。");
      return;
    }
    // The pairing code is for the address in the box; until it is saved the session still points at the old one.
    if (apiBaseUrlInput.trim() !== apiBaseUrl) {
      setStatus("请先保存 Control Plane 地址。");
      return;
    }
    setStatus("配对中…");
    try {
      await services.session.exchange(pairingCode, {
        // Unique per pairing: the backend creates a device per exchange and (UserId, Name) is unique, so a reused name returns 500.
        deviceName: `Jarvis Mobile ${Math.random().toString(36).slice(2, 8).padEnd(6, "0")}`,
        platform: Platform.OS,
        capabilities: ["microphone", "notifications"]
      });
      await services.feed.refresh();
      await services.lifecycle.recoverForeground();
      setStatus("已配对");
      await loadDesktopDevices();
      await refreshEmailAccounts();
      syncFeedState();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "配对失败");
    }
  }

  async function createTask(): Promise<void> {
    const goal = taskGoal.trim();
    if (!goal) {
      setStatus("请输入任务目标。");
      return;
    }

    setTaskBusy(true);
    try {
      const currentConversationId = conversationId ?? (await services.conversation.open()).id;
      setConversationId(currentConversationId);
      const allowedRoot = taskAllowedRoot.trim();
      const request = buildMobileTaskRequest({
        conversationId: currentConversationId,
        goal,
        allowedRoot,
        preferredDesktopDeviceId: preferredDeviceId
      });
      await services.session.postJson("/api/v1/tasks", request, createMobileIdempotencyKey("mobile-task"));
      await services.feed.refresh();
      syncFeedState();
      setTaskGoal("");
      setStatus(allowedRoot ? "Codex 任务已提交" : "后台任务已提交");
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "任务提交失败");
    } finally {
      setTaskBusy(false);
    }
  }

  async function cancelTask(taskId: string): Promise<void> {
    setTaskBusy(true);
    try {
      await services.session.postJson(
        `/api/v1/tasks/${encodeURIComponent(taskId)}/cancel`,
        {},
        createMobileIdempotencyKey(`mobile-task-cancel-${taskId}`));
      await services.feed.refresh();
      syncFeedState();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "任务取消失败");
    } finally {
      setTaskBusy(false);
    }
  }

  async function updateNotification(notificationId: string, action: "read" | "dismiss"): Promise<void> {
    try {
      await services.feed.markNotification(
        notificationId,
        action,
        createMobileIdempotencyKey(`mobile-notification-${action}-${notificationId}`));
      syncFeedState();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "通知更新失败");
    }
  }

  async function acknowledgeNotification(notificationId: string): Promise<void> {
    try {
      await services.feed.acknowledgeNotification(notificationId);
      syncFeedState();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "通知动作失败");
    }
  }

  async function decideApproval(approvalId: string, decision: "approve" | "deny"): Promise<void> {
    try {
      await services.feed.decideApproval(
        approvalId,
        decision,
        "once",
        createMobileIdempotencyKey(`mobile-approval-${decision}-${approvalId}`));
      syncFeedState();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "审批处理失败");
    }
  }

  async function decideExternalAction(actionId: string, decision: "approve" | "reject", trustSkill = false): Promise<void> {
    setPanelsBusy(true);
    try {
      if (decision === "approve") {
        await services.panels.approveAction(actionId, trustSkill);
        setStatus(trustSkill ? "已批准执行并信任该技能" : "外部操作已批准执行");
      } else {
        await services.panels.rejectAction(actionId);
        setStatus("外部操作已拒绝");
      }
      await refreshWorkspacePanels();
      await services.feed.refresh();
      syncFeedState();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "外部操作处理失败");
    } finally {
      setPanelsBusy(false);
    }
  }

  async function runRoutineNow(routineId: string): Promise<void> {
    setPanelsBusy(true);
    try {
      const res = await services.panels.runRoutineNow(routineId);
      setStatus(res.succeeded ? `简报已执行：${res.summary.slice(0, 48)}` : `例程失败：${res.error ?? "未知错误"}`);
      await refreshWorkspacePanels();
      await services.feed.refresh();
      syncFeedState();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "执行例程失败");
    } finally {
      setPanelsBusy(false);
    }
  }

  async function handleReminderAction(reminderId: string, action: "complete" | "dismiss"): Promise<void> {
    setPanelsBusy(true);
    try {
      if (action === "complete") {
        await services.panels.completeReminder(reminderId);
        setStatus("提醒已完成");
      } else {
        await services.panels.dismissReminder(reminderId);
        setStatus("提醒已忽略");
      }
      await refreshWorkspacePanels();
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "提醒处理失败");
    } finally {
      setPanelsBusy(false);
    }
  }

  async function send(): Promise<void> {
    const text = draft.trim();
    const attachmentIds = pendingAttachments.map(a => a.id);
    if (!text && attachmentIds.length === 0) {
      return;
    }
    const sentAtMs = Date.now();
    setStatus("Jarvis 思考中…");
    try {
      if (!conversationId) setConversationId((await services.conversation.open()).id);
      await services.conversation.sendTyped(text, preferredDeviceId, attachmentIds);
      const repliedAtMs = Date.now();
      setDraft("");
      setPendingAttachments([]);
      setLastTurnTiming({ sentAtMs, repliedAtMs });
      await services.feed.refresh();
      await refreshWorkspacePanels();
      syncFeedState();
      setStatus("Agent 已回复");
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "发送失败");
    } finally {
      // Also after a failure: a failed turn stays in the conversation as a failed reply, and the draft is kept for resending.
      const openConversationId = services.conversation.conversationId;
      if (openConversationId) void refreshConversation(openConversationId);
    }
  }

  async function startVoice(): Promise<void> {
    try {
      await services.voice.start(async attempt => {
        let currentConversationId = conversationId;
        if (!currentConversationId) {
          currentConversationId = (await services.conversation.open()).id;
          attempt.checkpoint();
          setConversationId(currentConversationId);
        }

        // Adopt cleanup before awaiting permission/native session setup so a
        // background transition during either operation can still stop audio.
        attempt.adopt(() => services.audio.stop());
        await services.audio.start();
        attempt.checkpoint();

        // This phone's own device ID from the session, not a device-list pick: re-pairing leaves older mobile devices behind.
        if (!services.session.deviceId) await services.session.refresh();
        const currentMobileDeviceId = services.session.deviceId;
        attempt.checkpoint();
        if (!currentMobileDeviceId) {
          throw new Error("请先完成 Mobile 配对。");
        }
        const secret = await services.session.postJson<{
          realtimeSessionId: string;
          instructions: string;
          clientSecret: string;
          webRtcUrl: string;
          model: string;
          voice: string;
        }>(
          "/api/v1/realtime/client-secrets",
          buildMobileRealtimeBootstrapRequest(currentConversationId, currentMobileDeviceId),
          createMobileIdempotencyKey("mobile-realtime"));
        attempt.checkpoint();

        const transport = new ReactNativeWebRTCTransport({ boundary: createReactNativeWebRTCBoundary() });
        transport.mute(true);
        attempt.adopt(() => transport.close());
        const session = new RealtimeSession(createVoicePlaybackAgent(secret.voice), {
          config: { audio: { input: voiceInputConfig, output: { voice: secret.voice } } },
          transport,
          model: secret.model,
          historyStoreAudio: false,
          tracingDisabled: true
        });
        attempt.adopt(() => session.close());
        if (new URL(secret.webRtcUrl).protocol !== "https:") throw new Error("语音服务需要 HTTPS 地址。");
        await session.connect({ apiKey: secret.clientSecret, model: secret.model, url: secret.webRtcUrl });
        attempt.checkpoint();
        const path = `/api/v1/conversations/${encodeURIComponent(currentConversationId)}/turns/voice`;
        await services.registerVoiceSession(session, secret.realtimeSessionId, {
          submit: input => services.session.postJson(path, {
            realtimeSessionId: input.sessionId,
            turn: { clientRequestId: input.itemId, text: input.text, preferredDeviceId: preferredVoiceDevice.current ?? null }
          }, input.itemId),
          get: turnId => services.session.getJson(`${path}/${encodeURIComponent(turnId)}`),
          changed: (input, receipt) => {
            setVoiceReplies(rows => {
              const entry = { conversationId: currentConversationId, sessionId: input.sessionId, text: input.text, receipt };
              return rows.some(row => row.receipt.turnId === receipt.turnId)
                ? rows.map(row => row.receipt.turnId === receipt.turnId ? entry : row)
                : [...rows, entry];
            });
          },
          error: setStatus
        }, attempt);
        attempt.checkpoint();
        session.mute(false);
        attempt.commit();
        setVoiceSessionId(secret.realtimeSessionId);
      });
      setVoiceMuted(false);
      setStatus("语音已连接");
    } catch (error) {
      await services.voice.stop().catch(() => undefined);
      await services.stopVoice().catch(() => undefined);
      setVoiceSessionId(undefined);
      setVoiceMuted(false);
      setStatus(error instanceof Error ? error.message : "语音连接失败");
    }
  }

  async function stopVoice(): Promise<void> {
    await services.voice.stop().catch(() => undefined);
    await services.stopVoice().catch(() => undefined);
    setVoiceSessionId(undefined);
    setVoiceMuted(false);
    setStatus("语音已停止");
  }

  async function logout(): Promise<void> {
    try {
      await services.logout();
      setPairingCode("");
      setVoiceReplies([]);
      setMessages([]);
      setLastTurnTiming(undefined);
      setConversationId(undefined);
      setDesktopDevices([]);
      setPreferredDeviceId(undefined);
      setVoiceSessionId(undefined);
      setVoiceMuted(false);
      syncFeedState();
      setStatus("已注销并撤销会话，请重新配对。");
    } catch (error) {
      setStatus(error instanceof MobileApiError && error.status === 503
        ? "撤销暂不可用，语音和本地订阅已停止；凭据仍保留，请稍后重试注销。"
        : "撤销未完成，语音和本地订阅已停止；请稍后重试注销。");
    }
  }

  async function setAudioOutputRoute(route: "system" | "speaker"): Promise<void> {
    try {
      await services.audio.setOutputRoute(route);
      setAudioPolicy(services.audio.requestedOutputPolicy);
    } catch (error) {
      setStatus(error instanceof Error ? error.message : "音频路由设置失败");
    }
  }

  return (
    <SafeAreaView style={styles.safe}>
      <ScrollView contentContainerStyle={styles.content}>
        <Text style={styles.title}>Jarvis Mobile</Text>
        <Text style={styles.status}>{status}</Text>
        <TextInput
          value={apiBaseUrlInput}
          onChangeText={setApiBaseUrlInput}
          placeholder="http://192.168.1.10:5004 或 https://…"
          style={styles.input}
          autoCapitalize="none"
          autoCorrect={false}
          keyboardType="url"
        />
        <Button title="保存 Control Plane 地址" onPress={() => void saveApiBaseUrl()} />
        <Text style={styles.hint}>同一 Wi-Fi 下可填写电脑的局域网地址（如 http://192.168.1.10:5004）；公网地址必须使用 HTTPS；127.0.0.1 仅供模拟器/开发机回环测试。</Text>
        <View style={styles.row}>
          <TextInput value={pairingCode} onChangeText={setPairingCode} placeholder="输入 Desktop 配对码" style={styles.input} secureTextEntry />
          <Button title="配对" onPress={() => void pair()} />
        </View>
        <Text>任务 {taskCount} · 通知 {notificationCount} · 待审批 {approvalCount}</Text>
        <Text>首选 Desktop：{preferredDeviceId ?? "未选择"}</Text>
        {desktopDevices.map(device => (
          <View key={device.deviceId} style={styles.taskRow}>
            <Text style={styles.feedText}>{device.name ?? device.deviceId} · {device.platform ?? "desktop"} · {device.status}</Text>
            <Button
              title={device.deviceId === preferredDeviceId ? "已选择" : "选择"}
              onPress={() => setPreferredDeviceId(device.deviceId)}
              disabled={device.deviceId === preferredDeviceId || device.status === "disabled"}
            />
          </View>
        ))}
        <Text>邮箱接入（Outlook / Gmail）</Text>
        {emailAccounts.length > 0 ? emailAccounts.map(account => {
          const label = account.provider === "outlook" ? "Outlook" : "Gmail";
          return (
            <View key={account.provider} style={styles.taskRow}>
              <Text style={styles.feedText}>
                {label} · {account.connected
                  ? `已接入 ${account.displayAddress ?? label}`
                  : (account.oAuthReady ?? account.oauthReady)
                    ? "未接入"
                    : "待后端配置应用 ClientId"}
              </Text>
              {account.connected ? (
                <Button title="断开" onPress={() => void disconnectEmailAccount(account.provider)} disabled={emailBusy} />
              ) : (
                <Button title={`连接 ${label}`} onPress={() => void connectEmailAccount(account.provider)} disabled={emailBusy} />
              )}
            </View>
          );
        }) : (
          <View style={styles.row}>
            <Button title="连接 Outlook" onPress={() => void connectEmailAccount("outlook")} disabled={emailBusy} />
            <Button title="连接 Gmail" onPress={() => void connectEmailAccount("gmail")} disabled={emailBusy} />
            <Button title="刷新状态" onPress={() => void refreshEmailAccounts()} disabled={emailBusy} />
          </View>
        )}
        <View style={styles.taskRow}>
          <Text style={styles.feedText}>
            重要邮件巡检：{monitorEnabled ? `已启用（每 ${monitorIntervalMinutes} 分钟）` : "已暂停"}
            {monitorSummary ? ` · ${monitorSummary}` : ""}
          </Text>
          <Button
            title={monitorEnabled ? "暂停巡检" : "开启巡检"}
            onPress={() => void toggleEmailMonitor()}
            disabled={emailBusy}
          />
          <Button title="立即巡检" onPress={() => void runEmailMonitorNow()} disabled={emailBusy} />
        </View>
        <TextInput value={draft} onChangeText={setDraft} placeholder="直接输入任务或消息（如：帮我整理未读邮件）" style={styles.messageInput} multiline />
        {voiceReplies.filter(reply => reply.conversationId === conversationId).map(voiceReply => (
          <View key={voiceReply.receipt.turnId}>
            <Text>{voiceReply.text}</Text>
            {!voiceReply.receipt.assistantText ? (
              <Text>{voiceReply.receipt.acknowledgement ?? "思考中…"}</Text>
            ) : null}
            <Text>{voiceReply.receipt.assistantText ?? "处理中…"}</Text>
          </View>
        ))}
        {/* Voice turns are listed above from their receipts; these are the typed turns of the same conversation. */}
        {messages.filter(message => message.conversationId === conversationId && !message.realtimeSessionId
          && (message.role === "user" || message.role === "assistant")).map(message => (
          <Text key={message.id} style={styles.hint}>
            {message.role === "user" ? "我" : "Jarvis"}{message.status === "failed" ? "（失败）" : ""}：{message.text ?? "处理中…"}
          </Text>
        ))}
        {lastTurnTiming ? (
          <Text style={styles.hint}>
            发出 {new Date(lastTurnTiming.sentAtMs).toLocaleTimeString()} · 返回 {new Date(lastTurnTiming.repliedAtMs).toLocaleTimeString()}
          </Text>
        ) : null}
        <View style={styles.row}>
          <Button title="发送文字" onPress={() => void send()} />
          <Button title="开始语音" onPress={() => void startVoice()} />
        </View>
        <Text>
          语音：{voiceActive ? (voiceMuted ? "已静音" : "已连接") : "未连接"} ·
          期望路由：{audioPolicy} · 实际路由：{audioRoute}
        </Text>
        <View style={styles.row}>
          <Button
            title={voiceMuted ? "取消静音" : "静音"}
            onPress={() => {
              const next = !voiceMuted;
              services.muteVoice(next);
              setVoiceMuted(next);
            }}
            disabled={!voiceActive}
          />
          <Button title="打断回答" onPress={() => services.interruptVoice()} disabled={!voiceActive} />
          <Button title="扬声器" onPress={() => void setAudioOutputRoute("speaker")} disabled={!voiceActive} />
          <Button title="系统路由" onPress={() => void setAudioOutputRoute("system")} disabled={!voiceActive} />
          <Button title="停止语音" onPress={() => void stopVoice()} disabled={!voiceActive} />
        </View>
        <Button title="注销并撤销 Mobile 会话" onPress={() => void logout()} />
        <TextInput value={taskGoal} onChangeText={setTaskGoal} placeholder="任务目标（可委派给 Desktop）" style={styles.messageInput} multiline />
        <TextInput value={taskAllowedRoot} onChangeText={setTaskAllowedRoot} placeholder="Codex 读取根目录（可选，例如 /tmp/project）" style={styles.input} autoCapitalize="none" />
        <Button title="提交后台任务" onPress={() => void createTask()} disabled={taskBusy || !taskGoal.trim()} />
        {services.feed.tasks.map(task => (
          <View key={task.id} style={styles.taskRow}>
            <Text>{task.status} · {typeof task.goal === "string" ? task.goal : task.id}</Text>
            <Button title="取消" onPress={() => void cancelTask(task.id)} disabled={taskBusy} />
          </View>
        ))}
        <Text>通知中心</Text>
        {services.feed.notifications
          .map(notification => (
            <View key={notification.id} style={styles.taskRow}>
              <View style={styles.feedText}>
                <Text>{typeof notification.title === "string" ? notification.title : "通知"}</Text>
                <Text>{typeof notification.body === "string" ? notification.body : ""}</Text>
              </View>
              <View style={styles.row}>
                {notificationActionsFrom(notification.actionsJson).includes("acknowledge") ? (
                  <Button title="确认已处理" onPress={() => void acknowledgeNotification(notification.id)} />
                ) : null}
                <Button title="已读" onPress={() => void updateNotification(notification.id, "read")} />
                <Button title="忽略" onPress={() => void updateNotification(notification.id, "dismiss")} />
              </View>
            </View>
          ))}
        <Text>待审批</Text>
        {services.feed.approvals.map(approval => (
          <View key={approval.id} style={styles.taskRow}>
            <Text style={styles.feedText}>{typeof approval.reason === "string" ? approval.reason : approval.id}</Text>
            <View style={styles.row}>
              <Button title="批准本次" onPress={() => void decideApproval(approval.id, "approve")} />
              <Button title="拒绝" onPress={() => void decideApproval(approval.id, "deny")} />
            </View>
          </View>
        ))}
        <View style={styles.taskRow}>
          <Text>待确认外部操作（{pendingActions.length}）</Text>
          <Button title="刷新面板" onPress={() => void refreshWorkspacePanels()} disabled={panelsBusy} />
        </View>
        {pendingActions.map(action => {
          const preview = formatMobileActionPreview(action.payloadJson);
          const expanded = expandedActionIds.has(action.id);
          return (
            <View key={action.id} style={{ gap: 6, padding: 10, borderWidth: 1, borderColor: "#cbd5e1", borderRadius: 8, backgroundColor: "white" }}>
              <Text>{action.actionKind} · {action.provider}</Text>
              <Text style={styles.hint}>{action.summary}</Text>
              {preview ? (
                <View>
                  <Button
                    title={expanded ? "收起详情" : "查看详情/代码"}
                    onPress={() => {
                      setExpandedActionIds(prev => {
                        const next = new Set(prev);
                        if (next.has(action.id)) next.delete(action.id);
                        else next.add(action.id);
                        return next;
                      });
                    }}
                  />
                  {expanded ? <Text style={styles.hint}>{preview}</Text> : null}
                </View>
              ) : null}
              <View style={styles.row}>
                <Button title="批准执行" onPress={() => void decideExternalAction(action.id, "approve", false)} disabled={panelsBusy} />
                {action.actionKind === "skill.run" ? (
                  <Button title="批准并信任" onPress={() => void decideExternalAction(action.id, "approve", true)} disabled={panelsBusy} />
                ) : null}
                <Button title="拒绝" onPress={() => void decideExternalAction(action.id, "reject")} disabled={panelsBusy} />
              </View>
            </View>
          );
        })}
        <Text>定时简报与例程（{routines.length}）</Text>
        {routines.map(routine => (
          <View key={routine.id} style={styles.taskRow}>
            <View style={styles.feedText}>
              <Text>{routine.name} · {routine.actionKind}</Text>
              {routine.lastSummary ? <Text style={styles.hint}>{routine.lastSummary.slice(0, 120)}</Text> : null}
            </View>
            <Button title="立即运行" onPress={() => void runRoutineNow(routine.id)} disabled={panelsBusy} />
          </View>
        ))}
        <Text>待办提醒（{reminders.length}）</Text>
        {reminders.map(reminder => (
          <View key={reminder.id} style={styles.taskRow}>
            <Text style={styles.feedText}>{reminder.title}</Text>
            <View style={styles.row}>
              <Button title="完成" onPress={() => void handleReminderAction(reminder.id, "complete")} disabled={panelsBusy} />
              <Button title="忽略" onPress={() => void handleReminderAction(reminder.id, "dismiss")} disabled={panelsBusy} />
            </View>
          </View>
        ))}
      </ScrollView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safe: { flex: 1, backgroundColor: "#f6f7fb" },
  content: { padding: 24, gap: 16 },
  title: { fontSize: 28, fontWeight: "700" },
  status: { color: "#475569" },
  row: { flexDirection: "row", gap: 12, alignItems: "center" },
  input: { flex: 1, borderWidth: 1, borderColor: "#cbd5e1", borderRadius: 8, padding: 12, backgroundColor: "white" },
  messageInput: { minHeight: 96, borderWidth: 1, borderColor: "#cbd5e1", borderRadius: 8, padding: 12, backgroundColor: "white", textAlignVertical: "top" },
  hint: { color: "#64748b", fontSize: 12 },
  taskRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: 12 },
  feedText: { flex: 1 }
});

function buildQueryPath(path: string, query?: { cursor?: string; limit?: number }): string {
  const params = new URLSearchParams();
  params.set("limit", String(query?.limit ?? 100));
  if (query?.cursor) {
    params.set("cursor", query.cursor);
  }
  return `${path}?${params.toString()}`;
}
