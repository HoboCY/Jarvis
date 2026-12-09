import { useEffect, useRef, useState, type ReactNode } from "react";
import { Button, ConfigProvider, Modal, theme } from "antd";
import zhCN from "antd/locale/zh_CN";
import { Prompts } from "@ant-design/x";
import {
  Activity,
  Bell,
  Bot,
  ChevronRight,
  FolderOpen,
  Link2,
  ListChecks,
  Mail,
  MessageSquare,
  Mic,
  Moon,
  Plus,
  SendHorizontal,
  Settings,
  ShieldCheck,
  Sun,
  X
} from "lucide-react";
import { decodeSignalREventEnvelope } from "@jarvis/contracts-ts";
import "./app.css";
import { MarkdownMessage } from "./MarkdownMessage.js";
import { shouldAutoAttachScreenForVoice } from "./voice-screen-intent.js";

const UNREAD_EMAIL_TRIAGE_PROMPT = "帮我整理 Outlook 和 Gmail 的未读邮件：只列出最紧急需要处理的事和较重要但没那么紧急的事，并标出截止时间和建议动作，广告和推广邮件不用展示。";
import {
  formatElapsedSeconds,
  formatMessageTimestamp,
  formatTurnDuration,
  messageStatusLabel
} from "./message-time.js";
import {
  SettingsView,
  type SettingsKnowledgeDocument,
  type SettingsKnowledgeFolder,
  type SettingsKnowledgeFolderUpsertInput,
  type SettingsKnowledgeNoteUpsertInput,
  type SettingsKnowledgeSearchHit,
  type SettingsKnowledgeStatus,
  type SettingsKnowledgeUploadInput,
  type SettingsMcpServer,
  type SettingsMcpTestResult,
  type SettingsMcpUpsertInput,
  type SettingsMemoryItem,
  type SettingsProjectProfileItem,
  type SettingsProjectProfileUpsertInput,
  type SettingsRoutineItem,
  type SettingsRoutineUpsertInput,
  type SettingsSecretItem,
  type SettingsSecretUpsertInput,
  type SettingsShortcutStatus,
  type SettingsShortcutUpdateInput,
  type SettingsSkillItem,
  type SettingsSkillRunResult,
  type SettingsSkillUpsertInput,
  type SettingsTab,
  type ThemePreference
} from "./SettingsView.js";
import {
  appendReplyFragment,
  ConversationSelectionOperationCoordinator,
  restoreSelectedConversation,
  startupConversationErrorMessage,
  type ConversationSelectionSnapshot,
  type ReplyStream
} from "./conversation-flow.js";
import {
  canSendRealtimeText,
  canSendTextMessage,
  RealtimeAutoConnectGate,
  RealtimeConnectGate
} from "./realtime-connect-flow.js";
import {
  DesktopRealtimeController,
  mapRealtimeCancelResponse,
  mapRealtimeTaskStatusResponse,
  type DesktopRealtimePersistenceRetryReason,
  type DesktopRealtimeStatus,
  type DesktopRealtimeWakeState
} from "./realtime.js";
import type { DelegateObservation } from "./phase9b-realtime-observation.js";
import { createBrowserWakeAcknowledgementPlayer } from "./wake-acknowledgement.js";
import { builtInWakeWord, createSherpaWakeWordDetector } from "./wake-word.js";
import {
  DesktopTaskNotificationFeed,
  ensureActiveDesktopTaskNotificationFeed,
  refreshFeedIfCurrent,
  refreshOnBackendConnectionState,
  type DesktopNotification,
  type DesktopTask,
  type DesktopTaskArtifactState,
  type DesktopTerminalTaskState,
  type DesktopArtifactRestoreStatus,
  desktopTaskFrom,
  nonTerminalTaskStatuses,
  notificationDeliveredActionKey,
  notificationActionsFrom
} from "./task-feed.js";
import {
  DesktopApprovalFeed,
  ensureActiveDesktopApprovalFeed,
  type DesktopApproval
} from "./approval-feed.js";
import { parseDiagnostics, type DesktopDiagnostics } from "./diagnostics.js";
import { buildDesktopMobilePairingInput, mobilePairingFrom, type MobilePairing } from "./mobile-pairing.js";
import {
  applyBackendConnectionState,
  initialBackendConnectionState
} from "./backend-connection-state.js";
import {
  ApprovalActionCoordinator,
  clearOppositeApprovalRetryable,
  DesktopRealtimeActionCycle,
  DesktopActionRunner,
  DesktopLogicalActionAttemptLedger,
  desktopActionFailureFrom,
  desktopActionMessage,
  projectDesktopNotificationFeedback,
  scrollBehaviorForReducedMotion,
  submitTaskInputWithReconcile,
  TaskInputAttemptLedger,
  type TaskInputAnswers,
  type DesktopActionState,
  type DesktopActionFailureCode,
  type DesktopNotificationActionStates,
  type DesktopNotificationFeedbackAction
} from "./control-panel.js";
import {
  createDesktopActionFailureError,
  isDesktopActionFailureProjection,
  projectDesktopActionFailure
} from "./desktop-ipc.js";
import {
  desktopDeviceAudioLabel,
  desktopDeviceCanUseLocalAudio,
  desktopDeviceStatusLabel,
  parseDesktopDeviceBootstrap,
  type DesktopDevice
} from "./device-status.js";
import {
  DesktopRealtimeConnectionControl,
  DesktopRealtimeRetryControls
} from "./realtime-retry-controls.js";

type Message = {
  id: string;
  role: string;
  text: string | null;
  status: string;
  voiceAcknowledgement?: string | null;
  realtimeSessionId?: string | null;
  inputModality?: string | null;
  outputModality?: string | null;
  startedAtMs: number | null;
  completedAtMs: number | null;
};

type Conversation = {
  id: string;
  title: string;
  messages: Message[];
  messageCount: number;
};

type ConversationSummaryItem = {
  id: string;
  title: string;
  messageCount: number;
};

type DesktopEmailAccount = {
  provider: "outlook" | "gmail";
  connected: boolean;
  oauthReady: boolean;
  displayAddress: string | null;
  detail: string | null;
};

type DesktopEmailMonitorSettings = {
  enabled: boolean;
  intervalMinutes: number;
  maxEmailsPerCheck: number;
  useAiClassification: boolean;
  autoMarkReadOnList: boolean;
  vipSenders: string[];
  importantKeywords: string[];
  lastCheckedAtMs: number | null;
  lastSummary: string | null;
  lastError: string | null;
  connectedAccountCount: number;
};

function workspaceLabel(path: string): string {
  const normalized = path.replace(/[\\/]+$/, "");
  const parts = normalized.split(/[\\/]/);
  return parts[parts.length - 1] || normalized;
}

type ClientSecret = {
  realtimeSessionId: string;
  clientSecret: string;
  webRtcUrl: string;
  model: string;
  voice: string;
  instructions: string;
  wakeWord: {
    enabled: boolean;
    keyword: typeof builtInWakeWord;
  };
};

type Device = DesktopDevice;

type IconName =
  | "approvals"
  | "assistant"
  | "bell"
  | "chevron"
  | "close"
  | "conversation"
  | "diagnostics"
  | "link"
  | "microphone"
  | "new"
  | "send"
  | "settings"
  | "tasks";

type Phase9bDelegateTaskIpcState = Readonly<{
  conversationId?: string;
  bindingEpoch?: number;
  startCount: number;
  successCount: number;
  errorCount: number;
  lastErrorCategory: "unavailable" | "none" | DesktopActionFailureCode;
}>;

const waveformHeights = [4, 7, 11, 6, 15, 9, 18, 12, 18, 9, 15, 6, 11, 7, 4];

function Icon({ name, size = 20 }: { name: IconName; size?: number }) {
  switch (name) {
    case "approvals": return <ShieldCheck aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "assistant": return <Bot aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "bell": return <Bell aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "chevron": return <ChevronRight aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "close": return <X aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "conversation": return <MessageSquare aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "diagnostics": return <Activity aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "link": return <Link2 aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "microphone": return <Mic aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "new": return <Plus aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "send": return <SendHorizontal aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "settings": return <Settings aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
    case "tasks": return <ListChecks aria-hidden="true" className="icon" size={size} strokeWidth={1.75} />;
  }
}

function realtimeStatusLabel(status: DesktopRealtimeStatus): string {
  switch (status) {
    case "connected": return "语音在线";
    case "connecting": return "正在连接";
    case "degraded": return "需要处理";
    default: return "连接语音";
  }
}

function taskStatusLabel(status: string): string {
  const labels: Record<string, string> = {
    assigned: "已分配",
    cancellationRequested: "正在取消",
    queued: "等待中",
    recovering: "恢复中",
    running: "执行中",
    waitingForApproval: "等待审批",
    waitingForUserInput: "需要输入"
  };
  return labels[status] ?? status;
}

function approvalKindLabel(kind: DesktopApproval["kind"]): string {
  const labels: Record<DesktopApproval["kind"], string> = {
    command: "执行命令",
    externalWrite: "写入外部系统",
    fileWrite: "写入文件",
    permission: "请求权限"
  };
  return labels[kind];
}

function scrollToPanel(id: string): void {
  const reducedMotion = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;
  document.getElementById(id)?.scrollIntoView({
    behavior: scrollBehaviorForReducedMotion(reducedMotion),
    block: "start"
  });
}

function actionStatusLabel(state: DesktopActionState | undefined): string {
  switch (state?.status) {
    case "pending": return "处理中…";
    case "succeeded": return "已完成";
    case "retryable": return "失败，可重试";
    case "terminal": return "已停止";
    default: return "";
  }
}

function actionName(key: string): string {
  if (key.startsWith("task-cancel:")) return "取消任务";
  if (key.startsWith("task-input:")) return "提交任务输入";
  if (key.startsWith("approval-approve:")) return "批准操作";
  if (key.startsWith("approval-deny:")) return "拒绝操作";
  if (key.startsWith("notification-delivered:")) return "通知送达回执";
  if (key.startsWith("notification-acknowledge:")) return "确认通知";
  if (key.startsWith("notification-read:")) return "标记已读";
  if (key.startsWith("notification-dismiss:")) return "忽略通知";
  if (key === "diagnostics-refresh") return "运行诊断";
  if (key.startsWith("mobile-pairing:create:")) return "生成配对码";
  if (key === "realtime-connect") return "连接语音";
  if (key === "realtime-disconnect") return "断开语音";
  if (key === "realtime-retry-persistence") return "重试保存";
  if (key === "realtime-retry-wake") return "重试唤醒";
  return "操作";
}

function actionButtonLabel(
  state: DesktopActionState | undefined,
  initial: string,
  retry: string
): string {
  if (state?.status === "pending") {
    return "处理中…";
  }
  if (state?.status === "retryable") {
    return retry;
  }
  if (state?.status === "succeeded") {
    return "已完成";
  }
  if (state?.status === "terminal") {
    return "不可用";
  }
  return initial;
}

function actionUnavailable(state: DesktopActionState | undefined): boolean {
  return state?.status === "pending"
    || state?.status === "succeeded"
    || state?.status === "terminal";
}

function isCancelledDesktopAction(reason: unknown): boolean {
  const failure = projectDesktopActionFailure(reason);
  return failure.kind === "retryable" && failure.code === "cancelled";
}

const messageAuthors: Record<string, string> = {
  user: "你的指令",
  assistant: "Jarvis",
  tool: "工具",
  system: "系统"
};

function MessageMeta({ role, timestampMs, duration, status }: {
  role: string;
  timestampMs: number | null;
  duration?: string;
  status: string;
}) {
  const time = formatMessageTimestamp(timestampMs);
  return (
    <div className="message-meta">
      <strong>{messageAuthors[role] ?? "消息"}</strong>
      {time && timestampMs !== null ? (
        <time dateTime={new Date(timestampMs).toISOString()}>{time}</time>
      ) : null}
      {duration ? <span>{duration}</span> : null}
      <span>{status}</span>
    </div>
  );
}

function ActionFeedback({ state, label }: { state?: DesktopActionState; label?: string }): ReactNode {
  if (!state) {
    return null;
  }

  return (
    <p className={`action-feedback is-${state.status}`} role="status">
      {label ? `${label}：` : ""}{state.message ?? actionStatusLabel(state)}
    </p>
  );
}

const notificationFeedbackLabels: Record<DesktopNotificationFeedbackAction, string> = {
  delivered: "通知送达回执",
  acknowledge: "通知确认",
  read: "通知已读",
  dismiss: "通知忽略"
};

function NotificationActionFeedback({ states }: { states: DesktopNotificationActionStates }): ReactNode {
  const projection = projectDesktopNotificationFeedback(states);
  if (!projection.delivered && projection.actions.length === 0) {
    return null;
  }

  return (
    <div className="notification-feedback" aria-label="通知操作反馈">
      {projection.delivered ? (
        <div className="notification-delivery-feedback" aria-label="通知送达回执">
          <ActionFeedback
            state={projection.delivered.state}
            label={notificationFeedbackLabels.delivered}
          />
        </div>
      ) : null}
      {projection.actions.length > 0 ? (
        <div className="notification-action-feedback" aria-label="通知用户操作反馈">
          {projection.actions.map(entry => (
            <ActionFeedback
              key={entry.action}
              state={entry.state}
              label={notificationFeedbackLabels[entry.action]}
            />
          ))}
        </div>
      ) : null}
    </div>
  );
}

type RunDesktopAction = <T>(
  key: string,
  execute: (idempotencyKey: string) => Promise<T>
) => Promise<T>;

function taskFrom(value: unknown): DesktopTask {
  const task = desktopTaskFrom(value);
  if (!task) {
    throw new Error("Backend returned an invalid task.");
  }

  return task;
}

function TaskUserInputForm({
  task,
  onSubmitted,
  onReconcile,
  onError,
  runAction,
  getActionState
}: {
  task: DesktopTask;
  onSubmitted: () => Promise<void>;
  onReconcile: () => Promise<boolean>;
  onError: (error: unknown) => void;
  runAction: RunDesktopAction;
  getActionState: (key: string) => DesktopActionState | undefined;
}) {
  const pending = task.pendingUserInput;
  const [answers, setAnswers] = useState<Record<string, string>>({});
  const [submitting, setSubmitting] = useState(false);
  const attemptLedger = useRef<TaskInputAttemptLedger | undefined>(undefined);
  const baseActionKey = pending ? `task-input:${task.id}:${pending.requestId}` : "";
  if (pending && attemptLedger.current?.baseKey !== baseActionKey) {
    attemptLedger.current = new TaskInputAttemptLedger(baseActionKey);
  }
  if (!pending) {
    return null;
  }

  const draftAnswers: TaskInputAnswers = {};
  for (const question of pending.questions) {
    draftAnswers[question.id] = { answers: [(answers[question.id] ?? "").trim()] };
  }
  const draftAction = attemptLedger.current!.actionFor(draftAnswers);
  const actionState = getActionState(draftAction.actionKey);

  const submit = async (): Promise<void> => {
    if (pending.questions.some(question => !(answers[question.id] ?? "").trim())) {
      onError(new Error("请回答所有问题。"));
      return;
    }

    setSubmitting(true);
    try {
      const fixedAnswers: TaskInputAnswers = {};
      for (const question of pending.questions) {
        fixedAnswers[question.id] = { answers: [answers[question.id]!.trim()] };
      }
      const submission = await submitTaskInputWithReconcile({
        ledger: attemptLedger.current!,
        payload: fixedAnswers,
        reconcile: () => onReconcile(),
        runAction,
        submit: (prepared, idempotencyKey) => window.jarvis.submitTaskUserInput({
          taskId: task.id,
          requestId: pending.requestId,
          executionId: task.executionId,
          requestIdIsString: pending.requestIdIsString,
          answers: prepared.payload,
          idempotencyKey
        })
      });
      if (!submission) {
        onError(new Error("任务输入状态已变化，请刷新任务后再提交。"));
        return;
      }
      await onSubmitted();
    } catch (error) {
      onError(error);
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <form className="task-input-form" data-task-id={task.id} data-request-id={pending.requestId}
      data-request-id-is-string={pending.requestIdIsString} onSubmit={event => {
      event.preventDefault();
      void submit();
    }}>
      <fieldset disabled={submitting}>
        <legend>需要你的输入</legend>
        {pending.questions.map(question => (
          <div key={question.id}>
            <label htmlFor={`task-${task.id}-${question.id}`}>{question.header}</label>
            <p>{question.question}</p>
            {question.options && question.options.length > 0 && !question.isOther ? (
              <select
                id={`task-${task.id}-${question.id}`}
                value={answers[question.id] ?? ""}
                onChange={event => setAnswers(current => ({ ...current, [question.id]: event.target.value }))}
              >
                <option value="">请选择</option>
                {question.options.map(option => (
                  <option key={option.label} value={option.label}>{option.label}：{option.description}</option>
                ))}
              </select>
            ) : (
              <>
                {question.options && question.options.length > 0 ? (
                  <ul>
                    {question.options.map(option => <li key={option.label}>{option.label}: {option.description}</li>)}
                  </ul>
                ) : null}
                <input
                  id={`task-${task.id}-${question.id}`}
                  value={answers[question.id] ?? ""}
                  onChange={event => setAnswers(current => ({ ...current, [question.id]: event.target.value }))}
                  maxLength={4_000}
                  placeholder="请输入答案"
                />
              </>
            )}
          </div>
        ))}
        <button
          type="submit"
          data-testid="phase9b-answer-input"
          disabled={submitting || actionUnavailable(actionState)}
          aria-busy={submitting || actionState?.status === "pending"}
        >
          {submitting ? "提交中…" : actionButtonLabel(actionState, "提交答案", "重试提交")}
        </button>
        <ActionFeedback state={actionState} />
      </fieldset>
    </form>
  );
}

function notificationFrom(value: unknown): DesktopNotification {
  const item = asRecord(value);
  return {
    ...item,
    id: String(item.id),
    status: String(item.status),
    title: String(item.title),
    body: String(item.body),
    actions: notificationActionsFrom(item.actionsJson)
  };
}

function approvalFrom(value: unknown): DesktopApproval {
  const item = asRecord(value);
  const kind = String(item.kind);
  const status = String(item.status);
  if (!["command", "fileWrite", "permission", "externalWrite"].includes(kind)
    || !["pending", "approved", "denied", "expired", "cancelled"].includes(status)) {
    throw new Error("Backend returned an invalid approval.");
  }
  return {
    id: String(item.id),
    taskId: String(item.taskId),
    executionId: item.executionId === null || item.executionId === undefined ? null : String(item.executionId),
    deviceId: String(item.deviceId),
    kind: kind as DesktopApproval["kind"],
    reason: String(item.reason),
    status: status as DesktopApproval["status"],
    scope: item.scope === "once" || item.scope === "taskSession" ? item.scope : null,
    expiresAtMs: typeof item.expiresAtMs === "number" ? item.expiresAtMs : null
  };
}

function listItems(value: unknown): unknown[] {
  const item = asRecord(value);
  return Array.isArray(item.items) ? item.items : [];
}

function createTaskFeed(runAction: RunDesktopAction): DesktopTaskNotificationFeed {
  const getTaskPage = async (
    conversationId?: string,
    cursor?: string,
    status?: typeof nonTerminalTaskStatuses[number]
  ) => {
    const page = asRecord(await window.jarvis.getTasks({ conversationId, cursor, status }));
    const nextCursor = page.nextCursor;
    if (nextCursor !== undefined && nextCursor !== null && typeof nextCursor !== "string") {
      throw new Error("Backend returned an invalid task cursor.");
    }
    return {
      items: listItems(page).map(taskFrom),
      nextCursor: typeof nextCursor === "string" ? nextCursor : null
    };
  };
  return new DesktopTaskNotificationFeed({
    getTasks: getTaskPage,
    getAllTasks: (conversationId, cursor) => getTaskPage(conversationId, cursor),
    getUnreadNotifications: async () =>
      listItems(await window.jarvis.getNotifications()).map(notificationFrom),
    markDelivered: (notificationId, idempotencyKey) => window.jarvis.markNotificationDelivered({
      notificationId,
      idempotencyKey
    }),
    markRead: (notificationId, idempotencyKey) => window.jarvis.markNotificationRead({
      notificationId,
      idempotencyKey
    }),
    dismiss: (notificationId, idempotencyKey) => window.jarvis.dismissNotification({
      notificationId,
      idempotencyKey
    }),
    applyAction: (notificationId, actionId, idempotencyKey) => window.jarvis.applyNotificationAction({
      notificationId,
      actionId,
      idempotencyKey
    }),
    runAction
  });
}

function createApprovalFeed(): DesktopApprovalFeed {
  return new DesktopApprovalFeed({
    getPendingApprovals: async () =>
      listItems(await window.jarvis.getApprovals()).map(approvalFrom),
    decideApproval: async input => approvalFrom(await window.jarvis.decideApproval(input))
  });
}

function asRecord(value: unknown): Record<string, unknown> {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    throw new Error("Backend returned an invalid response.");
  }
  return value as Record<string, unknown>;
}

function conversationFrom(value: unknown): Conversation {
  const item = asRecord(value);
  return {
    id: String(item.id),
    title: String(item.title),
    messages: Array.isArray(item.messages) ? item.messages.map(messageFrom) : [],
    messageCount: Number(item.messageCount ?? 0)
  };
}

function messageFrom(value: unknown): Message {
  const item = asRecord(value);
  return {
    id: String(item.id),
    role: String(item.role),
    text: typeof item.text === "string" ? item.text : null,
    status: String(item.status),
    voiceAcknowledgement: typeof item.voiceAcknowledgement === "string" ? item.voiceAcknowledgement : null,
    realtimeSessionId: typeof item.realtimeSessionId === "string" ? item.realtimeSessionId : null,
    inputModality: typeof item.inputModality === "string" ? item.inputModality : null,
    outputModality: typeof item.outputModality === "string" ? item.outputModality : null,
    startedAtMs: typeof item.startedAtMs === "number" ? item.startedAtMs : null,
    completedAtMs: typeof item.completedAtMs === "number" ? item.completedAtMs : null
  };
}

function clientSecretFrom(value: unknown): ClientSecret {
  const item = asRecord(value);
  if (typeof item.clientSecret !== "string"
    || typeof item.realtimeSessionId !== "string"
    || typeof item.webRtcUrl !== "string"
    || typeof item.instructions !== "string"
    || !item.instructions.trim()) {
    throw new Error("Backend returned an invalid ephemeral realtime secret.");
  }
  if (typeof item.wakeWord !== "object" || item.wakeWord === null || Array.isArray(item.wakeWord)) {
    throw new Error("本地中文唤醒词未配置，请检查 WakeWord 设置。");
  }
  const wakeWord = item.wakeWord as Record<string, unknown>;
  if (wakeWord.enabled !== true
    || wakeWord.keyword !== builtInWakeWord) {
    throw new Error("本地中文唤醒词未配置，请检查 WakeWord 设置。");
  }
  const webRtcUrl = new URL(item.webRtcUrl);
  if (webRtcUrl.protocol !== "https:") {
    throw new Error("Backend returned an invalid Realtime WebRTC URL.");
  }
  return {
    realtimeSessionId: item.realtimeSessionId,
    clientSecret: item.clientSecret,
    webRtcUrl: webRtcUrl.toString(),
    model: String(item.model),
    voice: String(item.voice),
    instructions: item.instructions,
    wakeWord: {
      enabled: true,
      keyword: builtInWakeWord
    }
  };
}

async function requestApplicationAudioStream(): Promise<MediaStream> {
  if (!navigator.mediaDevices?.getUserMedia) {
    throw new Error("当前环境不支持麦克风，请使用已打包的桌面应用。");
  }
  try {
    return await navigator.mediaDevices.getUserMedia({ audio: true });
  } catch (error) {
    const detail = error instanceof Error ? ` ${error.message}` : "";
    throw new Error(`无法访问麦克风；请在系统设置中授予 Jarvis 麦克风权限后重试。${detail}`);
  }
}

function deviceFrom(value: unknown): Device {
  return parseDesktopDeviceBootstrap(value);
}

function phase9bTaskState(tasks: readonly DesktopTask[]): string {
  const status = tasks[0]?.status;
  switch (status) {
    case "assigned": return "starting";
    case "cancellationRequested": return "ending";
    case "queued": return "pending";
    case "recovering": return "restoring";
    case "running": return "running";
    case "waitingForApproval":
    case "waitingForUserInput": return "pending";
    case "succeeded": return "succeeded";
    case "failed": return "failed";
    case "cancelled": return "cancelled";
    case undefined: return "ready";
    default: return "error";
  }
}

function phase9bDeviceState(device: Device | undefined): string {
  switch (device?.status) {
    case "online": return "online";
    case "offline": return "offline";
    case "disabled": return "unavailable";
    default: return "unavailable";
  }
}

function boundedPhase9bCount(value: number): number {
  return Math.min(128, Math.max(0, Number.isSafeInteger(value) ? value : 0));
}

const THEME_STORAGE_KEY = "jarvis.desktop.theme.v2";

function loadSavedThemePreference(): ThemePreference {
  try {
    const saved = window.localStorage.getItem(THEME_STORAGE_KEY);
    if (saved === "dark" || saved === "light" || saved === "system") {
      return saved;
    }
  } catch {
    // Ignore storage access errors in restricted environments.
  }
  return "light";
}

export function App() {
  const [activeNav, setActiveNav] = useState<"assistant" | "conversation" | "tasks" | "approvals" | "settings">("assistant");
  const [activeView, setActiveView] = useState<"workspace" | "settings">("workspace");
  const [settingsTab, setSettingsTab] = useState<SettingsTab>("email");
  const [themePreference, setThemePreference] = useState<ThemePreference>(() => loadSavedThemePreference());
  const [systemDark, setSystemDark] = useState<boolean>(() =>
    window.matchMedia?.("(prefers-color-scheme: dark)").matches ?? false
  );
  const [version, setVersion] = useState("loading");
  const [conversation, setConversation] = useState<Conversation | undefined>();
  const [device, setDevice] = useState<Device | undefined>();
  const [status, setStatus] = useState<DesktopRealtimeStatus>("disconnected");
  const [remoteTrackCount, setRemoteTrackCount] = useState(0);
  const [persistenceRetryReason, setPersistenceRetryReason] = useState<DesktopRealtimePersistenceRetryReason>();
  const [error, setError] = useState<string | undefined>();
  const [draft, setDraft] = useState("");
  const [muted, setMuted] = useState(true);
  const [wakeState, setWakeState] = useState<DesktopRealtimeWakeState>("standby");
  const [conversationIdInput, setConversationIdInput] = useState("");
  const [tasks, setTasks] = useState<readonly DesktopTask[]>([]);
  const [terminalTasks, setTerminalTasks] = useState<readonly DesktopTerminalTaskState[]>([]);
  const [artifacts, setArtifacts] = useState<readonly DesktopTaskArtifactState[]>([]);
  const [artifactRestoreStatus, setArtifactRestoreStatus] = useState<DesktopArtifactRestoreStatus>("unavailable");
  const [notifications, setNotifications] = useState<readonly DesktopNotification[]>([]);
  const [approvals, setApprovals] = useState<readonly DesktopApproval[]>([]);
  const [resolvingApprovalIds, setResolvingApprovalIds] = useState<ReadonlySet<string>>(() => new Set());
  const [actionStates, setActionStates] = useState<Record<string, DesktopActionState>>({});
  const [actionAnnouncement, setActionAnnouncement] = useState("");
  const [backendConnectionState, setBackendConnectionState] = useState("connecting");
  const [delegateWire, setDelegateWire] = useState<{
    selection: ConversationSelectionSnapshot; observation: DelegateObservation;
  }>();
  const [delegateTaskIpcState, setDelegateTaskIpcState] = useState<Phase9bDelegateTaskIpcState>({
    startCount: 0,
    successCount: 0,
    errorCount: 0,
    lastErrorCategory: "unavailable"
  });
  const backendConnection = useRef(initialBackendConnectionState);
  const [diagnostics, setDiagnostics] = useState<DesktopDiagnostics | undefined>();
  const [mobilePairing, setMobilePairing] = useState<MobilePairing | undefined>();
  const [mobilePairingActionKey, setMobilePairingActionKey] = useState<string | undefined>();
  const [creatingMobilePairing, setCreatingMobilePairing] = useState(false);
  const [textTurnInFlight, setTextTurnInFlight] = useState(false);
  const textTurnInFlightRef = useRef(false);
  const [pendingTurn, setPendingTurn] = useState<{ conversationId: string; userMessageId: string; text: string; sentAtMs: number } | undefined>();
  const [replyStream, setReplyStream] = useState<ReplyStream | undefined>();
  const [pendingNowMs, setPendingNowMs] = useState(() => Date.now());
  const [workspaceRoot, setWorkspaceRoot] = useState<string | undefined>();
  const [allowWriteFiles, setAllowWriteFiles] = useState(false);
  const [allowRunCommands, setAllowRunCommands] = useState(false);
  const voiceRefreshGeneration = useRef(0);
  const voiceWorkspace = useRef({ workspaceRoot, allowWriteFiles, allowRunCommands });
  voiceWorkspace.current = { workspaceRoot, allowWriteFiles, allowRunCommands };
  const [recentConversations, setRecentConversations] = useState<readonly ConversationSummaryItem[]>([]);
  const [emailAccounts, setEmailAccounts] = useState<readonly DesktopEmailAccount[]>([]);
  const [emailBusyProvider, setEmailBusyProvider] = useState<"outlook" | "gmail" | undefined>();
  const [emailNotice, setEmailNotice] = useState<string | undefined>();
  const [emailMonitor, setEmailMonitor] = useState<DesktopEmailMonitorSettings | undefined>();
  const [monitorBusy, setMonitorBusy] = useState(false);
  const [monitorNotice, setMonitorNotice] = useState<string | undefined>();
  const [vipInput, setVipInput] = useState("");
  const [keywordInput, setKeywordInput] = useState("");
  const [mcpServers, setMcpServers] = useState<readonly SettingsMcpServer[]>([]);
  const [mcpBusy, setMcpBusy] = useState(false);
  const [mcpNotice, setMcpNotice] = useState<string | undefined>();
  const [mcpTestResults, setMcpTestResults] = useState<Readonly<Record<string, SettingsMcpTestResult>>>({});
  const [routines, setRoutines] = useState<readonly SettingsRoutineItem[]>([]);
  const [routinesBusy, setRoutinesBusy] = useState(false);
  const [routinesNotice, setRoutinesNotice] = useState<string | undefined>();
  const [memoryFacts, setMemoryFacts] = useState<readonly SettingsMemoryItem[]>([]);
  const [memoryBusy, setMemoryBusy] = useState(false);
  const [memoryQuery, setMemoryQuery] = useState("");
  const [knowledgeStatus, setKnowledgeStatus] = useState<SettingsKnowledgeStatus | null>(null);
  const [knowledgeDocuments, setKnowledgeDocuments] = useState<readonly SettingsKnowledgeDocument[]>([]);
  const [knowledgeFolders, setKnowledgeFolders] = useState<readonly SettingsKnowledgeFolder[]>([]);
  const [knowledgeSearchHits, setKnowledgeSearchHits] = useState<readonly SettingsKnowledgeSearchHit[]>([]);
  const [knowledgeSearchMode, setKnowledgeSearchMode] = useState<string | null>(null);
  const [knowledgeBusy, setKnowledgeBusy] = useState(false);
  const [knowledgeNotice, setKnowledgeNotice] = useState<string | undefined>();
  const [projectProfiles, setProjectProfiles] = useState<readonly SettingsProjectProfileItem[]>([]);
  const [projectProfilesBusy, setProjectProfilesBusy] = useState(false);
  const [projectProfilesNotice, setProjectProfilesNotice] = useState<string | undefined>();
  const [pendingAttachments, setPendingAttachments] = useState<ReadonlyArray<{
    id: string;
    fileName: string;
    contentType: string;
    isImage: boolean;
    previewDataUrl?: string;
  }>>([]);
  const pendingAttachmentsRef = useRef<readonly { id: string }[]>([]);
  pendingAttachmentsRef.current = pendingAttachments;
  const [attachmentUploading, setAttachmentUploading] = useState(false);
  const attachmentFileInputRef = useRef<HTMLInputElement | null>(null);
  const composerInputRef = useRef<HTMLInputElement | null>(null);
  const [captureBusy, setCaptureBusy] = useState(false);
  const [capturePickerOpen, setCapturePickerOpen] = useState(false);
  const [captureSources, setCaptureSources] = useState<ReadonlyArray<{
    id: string;
    name: string;
    kind: "screen" | "window";
    thumbnailDataUrl: string;
  }>>([]);
  const [screenPermissionDenied, setScreenPermissionDenied] = useState(false);
  const [dragOverComposer, setDragOverComposer] = useState(false);
  const [shortcutStatus, setShortcutStatus] = useState<SettingsShortcutStatus | undefined>();
  const [shortcutBusy, setShortcutBusy] = useState(false);
  const [shortcutNotice, setShortcutNotice] = useState<string | undefined>();
  const [voiceAutoScreen, setVoiceAutoScreen] = useState<boolean>(() => {
    try {
      return localStorage.getItem("jarvis:voice-auto-screen") !== "false";
    } catch {
      return true;
    }
  });
  const voiceAutoScreenRef = useRef(voiceAutoScreen);
  voiceAutoScreenRef.current = voiceAutoScreen;
  const [skills, setSkills] = useState<readonly SettingsSkillItem[]>([]);
  const [skillsBusy, setSkillsBusy] = useState(false);
  const [skillsNotice, setSkillsNotice] = useState<string | undefined>();
  const [skillRunResults, setSkillRunResults] = useState<Readonly<Record<string, SettingsSkillRunResult>>>({});
  const [secrets, setSecrets] = useState<readonly SettingsSecretItem[]>([]);
  const [secretsBusy, setSecretsBusy] = useState(false);
  const [secretsNotice, setSecretsNotice] = useState<string | undefined>();
  const [externalActions, setExternalActions] = useState<ReadonlyArray<{
    id: string;
    actionKind: string;
    provider: string;
    summary: string;
    status: string;
    payloadJson?: string | null;
  }>>([]);
  const [busyExternalActionIds, setBusyExternalActionIds] = useState<ReadonlySet<string>>(() => new Set());
  const [expandedExternalActionIds, setExpandedExternalActionIds] = useState<ReadonlySet<string>>(() => new Set());
  const conversationScrollRef = useRef<HTMLDivElement | null>(null);
  const controller = useRef<DesktopRealtimeController | undefined>(undefined);
  const shutdownStarted = useRef(false);
  const shutdownRequests = useRef(new Set<string>());
  const conversationRef = useRef<Conversation | undefined>(undefined);
  const conversationCoordinator = useRef<ConversationSelectionOperationCoordinator | undefined>(undefined);
  const conversationCreateFlow = useRef<{
    generation: number;
    operation: Promise<Conversation | undefined>;
  } | undefined>(undefined);
  const startupSelectionRetry = useRef<string | undefined>(undefined);
  const connectGate = useRef<RealtimeConnectGate | undefined>(undefined);
  const autoConnectGate = useRef<RealtimeAutoConnectGate | undefined>(undefined);
  const actionRunner = useRef<DesktopActionRunner | undefined>(undefined);
  const realtimeActionCycle = useRef<DesktopRealtimeActionCycle | undefined>(undefined);
  const mobilePairingAttempts = useRef(new DesktopLogicalActionAttemptLedger("mobile-pairing:create"));
  const approvalCoordinator = useRef(new ApprovalActionCoordinator());
  const feed = useRef<DesktopTaskNotificationFeed | undefined>(undefined);
  const approvalFeed = useRef<DesktopApprovalFeed | undefined>(undefined);
  const activeConversationId = useRef<string | undefined>(undefined);
  conversationCoordinator.current ??= new ConversationSelectionOperationCoordinator();
  activeConversationId.current = conversationRef.current?.id;
  connectGate.current ??= new RealtimeConnectGate();
  autoConnectGate.current ??= new RealtimeAutoConnectGate();
  actionRunner.current ??= new DesktopActionRunner({
    onStateChange: state => {
      setActionStates(current => ({ ...current, [state.key]: state }));
      setActionAnnouncement(
        state.message
          ? `${actionName(state.key)}${actionStatusLabel(state)}：${state.message}`
          : `${actionName(state.key)}${actionStatusLabel(state)}`);
    },
    onStateReset: key => {
      setActionStates(current => {
        if (!(key in current)) {
          return current;
        }
        const next = { ...current };
        delete next[key];
        return next;
      });
    }
  });
  realtimeActionCycle.current ??= new DesktopRealtimeActionCycle(actionRunner.current);

  const runAction: RunDesktopAction = (key, execute) => actionRunner.current!.run(key, execute);
  feed.current = ensureActiveDesktopTaskNotificationFeed(feed.current, () => createTaskFeed(runAction));
  approvalFeed.current = ensureActiveDesktopApprovalFeed(approvalFeed.current, createApprovalFeed);

  const getActionState = (key: string): DesktopActionState | undefined => actionStates[key];
  const mobilePairingActionState = mobilePairingActionKey
    ? getActionState(mobilePairingActionKey)
    : undefined;

  async function refreshFeed(
    conversationId?: string,
    conversationGeneration?: number
  ): Promise<void> {
    if (conversationId === undefined) {
      return;
    }
    const currentFeed = feed.current;
    if (!currentFeed
      || conversationGeneration !== undefined
      && !isCurrentConversationOperation(conversationGeneration)) {
      return;
    }

    await refreshFeedIfCurrent(
      currentFeed,
      () => feed.current,
      (nextTasks, nextNotifications, _nextArtifacts, nextTerminalTasks) => {
        if (conversationGeneration !== undefined
          && !isCurrentConversationOperation(conversationGeneration)) {
          return;
        }
        setTasks(nextTasks);
        setTerminalTasks(nextTerminalTasks ?? currentFeed.terminalTasks);
        setArtifacts(currentFeed.artifacts);
        setArtifactRestoreStatus(currentFeed.artifactRestoreStatus);
        setNotifications(nextNotifications);
      },
      conversationId);
  }

  async function refreshApprovals(): Promise<void> {
    const current = approvalFeed.current;
    if (!current) {
      return;
    }
    await current.refresh();
    if (approvalFeed.current === current) {
      setApprovals(current.approvals);
    }
  }

  async function reconcileTaskInput(taskId: string, requestId: string): Promise<boolean> {
    const latest = taskFrom(await window.jarvis.getTaskStatus(taskId));
    return latest.status === "waitingForUserInput"
      && latest.pendingUserInput?.requestId === requestId;
  }

  async function loadDiagnostics(): Promise<void> {
    const actionKey = "diagnostics-refresh";
    if (actionRunner.current!.get(actionKey)?.status === "succeeded") {
      actionRunner.current!.reset(actionKey);
    }
    setError(undefined);
    try {
      const parsed = await runAction(actionKey, async () =>
        parseDiagnostics(await window.jarvis.getDiagnostics()));
      setDiagnostics(parsed);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    }
  }

  async function createMobilePairing(): Promise<void> {
    let attempt = mobilePairingAttempts.current.current;
    if (!attempt || actionRunner.current!.get(attempt.actionKey)?.status === "succeeded") {
      attempt = mobilePairingAttempts.current.begin();
      setMobilePairingActionKey(attempt.actionKey);
    }
    const actionKey = attempt.actionKey;
    setCreatingMobilePairing(true);
    setError(undefined);
    try {
      const pairing = await runAction(actionKey, async idempotencyKey =>
        mobilePairingFrom(await window.jarvis.createMobilePairing(
          buildDesktopMobilePairingInput(idempotencyKey))));
      setMobilePairing(pairing);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setCreatingMobilePairing(false);
    }
  }

  useEffect(() => {
    feed.current = ensureActiveDesktopTaskNotificationFeed(feed.current, () => createTaskFeed(runAction));
    approvalFeed.current = ensureActiveDesktopApprovalFeed(approvalFeed.current, createApprovalFeed);
    let effectActive = true;
    void window.jarvis.getAppVersion().then(setVersion);
    void window.jarvis.getDesktopDevice()
      .then(value => setDevice(deviceFrom(value)))
      .catch(reason => setError(desktopActionMessage(reason)));

    const removeEventListener = window.jarvis.onBackendEvent(value => {
      try {
        if (typeof value === "object"
          && value !== null
          && !Array.isArray(value)
          && (value as Record<string, unknown>).type === "email.connectionUpdated") {
          setEmailNotice(undefined);
          void refreshEmailAccounts();
          return;
        }

        if (value && typeof value === "object" && (value as { type?: string }).type === "message.assistant.delta") {
          setReplyStream(current => appendReplyFragment(current, (value as { payload?: unknown }).payload));
          return;
        }

        if (value && typeof value === "object" && (value as { type?: string }).type === "message.assistant.created") {
          const payload = (value as { payload?: { conversationId?: string; voiceTurn?: boolean } }).payload;
          // A typed turn sent from this window refreshes when its request settles; refreshing earlier would show
          // the message next to its own pending bubble. Every other reply update (voice turns, another device,
          // a background task result written back into a reply) refreshes here.
          if (payload?.conversationId && payload.conversationId === conversationRef.current?.id
            && (payload.voiceTurn || !textTurnInFlightRef.current)) {
            const id = payload.conversationId;
            void refreshActiveConversation(id, conversationCoordinator.current!.capture(id));
          }
          return;
        }

        const currentFeed = feed.current;
        if (!currentFeed) {
          return;
        }

        const decoded = decodeSignalREventEnvelope(value);
        const feedBinding = currentFeed.captureConversationBinding();
        const taskEventBeforeConversationSelection = feedBinding.conversationId === undefined
          && (decoded.type === "task.updated" || decoded.type === "task.eventAdded");
        void Promise.all([
          taskEventBeforeConversationSelection
            ? Promise.resolve()
            : currentFeed.applyEvent(decoded, feedBinding),
          approvalFeed.current?.applyEvent({ eventId: decoded.eventId, type: decoded.type })
        ])
          .then(() => {
            if (!effectActive) {
              return;
            }
            if (feed.current !== currentFeed) {
              return;
            }
            if (currentFeed.isCurrentConversationBinding(feedBinding)) {
              setTasks(currentFeed.tasks);
              setTerminalTasks(currentFeed.terminalTasks);
              setArtifacts(currentFeed.artifacts);
              setArtifactRestoreStatus(currentFeed.artifactRestoreStatus);
            }
            setNotifications(currentFeed.notifications);
            setApprovals(approvalFeed.current?.approvals ?? []);
          })
          .catch(reason => {
            if (effectActive) {
              setError(desktopActionMessage(reason));
            }
          });
      } catch (reason) {
        if (effectActive) {
          setError(desktopActionMessage(reason));
        }
      }
    });
    const applyConnectionState = (value: unknown): void => {
      const next = applyBackendConnectionState(backendConnection.current, value);
      if (next === backendConnection.current) {
        return;
      }
      backendConnection.current = next;
      const state = next.state;
      setBackendConnectionState(state);
      void refreshOnBackendConnectionState(state, refreshFeed, activeConversationId.current).catch(reason => {
        if (effectActive) {
          setError(desktopActionMessage(reason));
        }
      });
      if (state === "connected") {
        void refreshApprovals().catch(reason => {
          if (effectActive) {
            setError(desktopActionMessage(reason));
          }
        });
      }
    };
    const removeConnectionListener = window.jarvis.onBackendConnectionState(value => {
      try {
        applyConnectionState(value);
      } catch (reason) {
        if (effectActive) {
          setError(desktopActionMessage(reason));
        }
      }
    });
    const removeShutdownListener = window.jarvis.onPrepareShutdown(({ requestId }) => {
      if (shutdownRequests.current.has(requestId)) {
        return;
      }
      shutdownRequests.current.add(requestId);
      shutdownStarted.current = true;
      connectGate.current!.freeze();
      const activeController = controller.current;
      activeController?.freezeForShutdown();
      setMuted(true);
      setWakeState("standby");
      void (async () => {
        let shutdownStatus: "completed" | "failed" = "completed";
        try {
          if (!await connectGate.current!.waitForCompletion(4_000)) {
            shutdownStatus = "failed";
          }
          const controllerAfterConnect = controller.current;
          controllerAfterConnect?.freezeForShutdown();
          if (controllerAfterConnect && !await controllerAfterConnect.disconnect("desktop-quit")) {
            shutdownStatus = "failed";
          }
          controller.current = undefined;
          setRemoteTrackCount(0);
        } catch {
          shutdownStatus = "failed";
        }
        try {
          await window.jarvis.acknowledgeShutdown({ requestId, status: shutdownStatus });
        } catch {
          // Main's bounded timeout path performs the trusted fallback.
        }
      })();
    });
    void window.jarvis.getBackendConnectionState()
      .then(applyConnectionState)
      .catch(reason => {
        if (effectActive) {
          setError(desktopActionMessage(reason));
        }
      });
    const startupConnection = autoConnectGate.current!.run(async () => {
      if (!await restoreConversationForStartup()) {
        return;
      }
      await runAction("realtime-connect", () => connectGate.current!.run(connect)).catch(reason => {
        if (!isCancelledDesktopAction(reason)) {
          setError(desktopActionMessage(reason));
        }
      });
    });
    void startupConnection?.catch(() => undefined);
    return () => {
      effectActive = false;
      removeEventListener();
      removeConnectionListener();
      removeShutdownListener();
      feed.current?.dispose();
      approvalFeed.current?.dispose();
    };
  }, []);

  useEffect(() => {
    void refreshFeed(conversation?.id).catch(reason =>
      setError(desktopActionMessage(reason)));
    void refreshApprovals().catch(reason =>
      setError(desktopActionMessage(reason)));
  }, [conversation?.id]);

  useEffect(() => () => {
    if (!shutdownStarted.current) {
      void controller.current?.disconnect("desktop-closed");
    }
  }, []);

  function isCurrentConversationOperation(generation: number): boolean {
    return !shutdownStarted.current && conversationCoordinator.current!.isCurrent(generation);
  }

  function setActiveConversation(
    next: Conversation,
    generation?: number,
    expectedConversationId?: string
  ): boolean {
    if (expectedConversationId !== undefined
      && conversationRef.current?.id !== expectedConversationId) {
      return false;
    }
    if (!conversationCoordinator.current!.markActive(next.id, generation)
      || (generation !== undefined && !isCurrentConversationOperation(generation))) {
      return false;
    }
    const currentFeed = feed.current;
    if (currentFeed) {
      currentFeed.selectConversation(next.id);
      setTasks(currentFeed.tasks);
      setTerminalTasks(currentFeed.terminalTasks);
      setArtifacts(currentFeed.artifacts);
      setArtifactRestoreStatus(currentFeed.artifactRestoreStatus);
    }
    conversationRef.current = next;
    activeConversationId.current = next.id;
    startupSelectionRetry.current = undefined;
    setConversation(next);
    setConversationIdInput(next.id);
    return true;
  }

  function setActiveConversationFromBinding(
    next: Conversation,
    binding: ConversationSelectionSnapshot,
    expectedConversationId: string
  ): boolean {
    if (!conversationCoordinator.current!.owns(
      binding,
      conversationRef.current?.id,
      shutdownStarted.current)) {
      return false;
    }
    return setActiveConversation(
      next,
      conversationCoordinator.current!.currentGeneration,
      expectedConversationId);
  }

  async function refreshActiveConversation(id: string, selection: ConversationSelectionSnapshot): Promise<void> {
    const generation = ++voiceRefreshGeneration.current;
    try {
      const value = await window.jarvis.getConversation(id);
      if (generation === voiceRefreshGeneration.current) setActiveConversationFromBinding(conversationFrom(value), selection, id);
    } catch (reason) {
      if (conversationCoordinator.current!.owns(selection, conversationRef.current?.id, shutdownStarted.current))
        setError(desktopActionMessage(reason));
    }
  }

  async function persistConversationSelection(
    next: Conversation,
    generation = conversationCoordinator.current!.currentGeneration
  ): Promise<boolean> {
    if (!isCurrentConversationOperation(generation)
      || conversationRef.current?.id !== next.id) {
      return false;
    }
    try {
      return await conversationCoordinator.current!.persist(
        generation,
        next.id,
        () => window.jarvis.setConversationSelection(next.id));
    } catch (reason) {
      if (isCurrentConversationOperation(generation) && conversationRef.current?.id === next.id) {
        setError(desktopActionMessage(reason));
      }
      return false;
    }
  }

  async function disconnectControllerForConversationSwitch(
    generation: number,
    nextConversationId: string
  ): Promise<boolean> {
    if (!isCurrentConversationOperation(generation)) {
      return false;
    }
    const activeController = controller.current;
    if (!activeController) {
      if (conversationRef.current?.id !== nextConversationId) {
        setStatus("disconnected");
        setPersistenceRetryReason(undefined);
      }
      return true;
    }
    if (activeController.activeConversationId === nextConversationId) {
      return true;
    }

    try {
      if (!await activeController.disconnect("conversation-switch")) {
        if (isCurrentConversationOperation(generation)) {
          setError("旧 Realtime Session 的消息尚未保存，请先重试保存。");
        }
        return false;
      }
      if (!isCurrentConversationOperation(generation)) {
        return false;
      }
      if (controller.current === activeController) {
        controller.current = undefined;
        setRemoteTrackCount(0);
        setWakeState("standby");
        setMuted(true);
        setPersistenceRetryReason(undefined);
        setStatus("disconnected");
      } else if (controller.current !== undefined) {
        return false;
      }
      return true;
    } catch (reason) {
      if (isCurrentConversationOperation(generation)) {
        setError(desktopActionMessage(reason));
      }
      return false;
    }
  }

  async function activateConversationAndPersist(
    next: Conversation,
    generation: number
  ): Promise<boolean> {
    if (!await disconnectControllerForConversationSwitch(generation, next.id)) {
      return false;
    }
    const previous = conversationRef.current;
    const previousWasPersisted = previous !== undefined
      && conversationCoordinator.current!.isPersisted(previous.id);
    if (!setActiveConversation(next, generation)) {
      return false;
    }
    if (await persistConversationSelection(next, generation)) {
      return true;
    }
    if (isCurrentConversationOperation(generation) && conversationRef.current?.id === next.id) {
      if (previous !== undefined) {
        if (setActiveConversation(previous, generation) && previousWasPersisted) {
          conversationCoordinator.current!.markPersisted(previous.id, generation);
        }
      } else if (conversationCoordinator.current!.resetActive(generation)) {
        conversationRef.current = undefined;
        activeConversationId.current = undefined;
        feed.current?.selectConversation(undefined);
        setTasks([]);
        setTerminalTasks([]);
        setArtifacts([]);
        setArtifactRestoreStatus("unavailable");
        setConversation(undefined);
        setConversationIdInput("");
      }
    }
    return false;
  }

  async function createConversationFor(
    generation: number,
    onError?: (reason: unknown) => void
  ): Promise<Conversation | undefined> {
    if (!isCurrentConversationOperation(generation)) {
      return undefined;
    }
    const existing = conversationCreateFlow.current;
    if (existing?.generation === generation) {
      return await existing.operation;
    }
    const operation = (async (): Promise<Conversation | undefined> => {
      try {
        const value = await window.jarvis.createConversation({
          title: "Desktop Realtime",
          idempotencyKey: crypto.randomUUID()
        });
        if (!isCurrentConversationOperation(generation)) {
          return undefined;
        }
        const next = conversationFrom(value);
        if (!await activateConversationAndPersist(next, generation)) {
          return undefined;
        }
        return next;
      } catch (reason) {
        onError?.(reason);
        if (isCurrentConversationOperation(generation)) {
          setError(desktopActionMessage(reason));
        }
        return undefined;
      }
    })();
    const current = { generation, operation };
    conversationCreateFlow.current = current;
    try {
      return await operation;
    } finally {
      if (conversationCreateFlow.current === current) {
        conversationCreateFlow.current = undefined;
      }
    }
  }

  async function createConversation(): Promise<Conversation | undefined> {
    if (shutdownStarted.current) {
      return undefined;
    }
    const generation = conversationCoordinator.current!.begin();
    setError(undefined);
    return await conversationCoordinator.current!.track(
      () => createConversationFor(generation));
  }

  async function loadConversation(overrideConversationId?: string): Promise<void> {
    if (shutdownStarted.current) {
      return;
    }
    const generation = conversationCoordinator.current!.begin();
    const conversationId = (overrideConversationId ?? conversationIdInput).trim();
    if (!conversationId) {
      return;
    }
    setError(undefined);
    await conversationCoordinator.current!.track(async () => {
      try {
        const value = await window.jarvis.getConversation(conversationId);
        if (!isCurrentConversationOperation(generation)) {
          return;
        }
        const next = conversationFrom(value);
        await activateConversationAndPersist(next, generation);
        void refreshRecentConversations();
      } catch (reason) {
        if (isCurrentConversationOperation(generation)) {
          setError(desktopActionMessage(reason));
        }
      }
    });
  }

  function isConversationNotFound(reason: unknown): boolean {
    return isDesktopActionFailureProjection(reason) && reason.code === "not_found";
  }

  async function restoreConversationForStartupOperation(generation: number): Promise<boolean> {
    if (!isCurrentConversationOperation(generation)) {
      return false;
    }
    try {
      let lastFailureReason: unknown;
      const result = await restoreSelectedConversation({
        readSelection: async () => {
          const selection = await window.jarvis.getConversationSelection();
          if (!isCurrentConversationOperation(generation)) {
            throw new Error("Conversation operation is stale.");
          }
          return selection;
        },
        load: async conversationId => {
          if (!isCurrentConversationOperation(generation)) {
            throw new Error("Conversation operation is stale.");
          }
          try {
            const value = await window.jarvis.getConversation(conversationId);
            if (!isCurrentConversationOperation(generation)) {
              throw new Error("Conversation operation is stale.");
            }
            return conversationFrom(value);
          } catch (reason) {
            lastFailureReason = reason;
            throw reason;
          }
        },
        clear: async () => {
          try {
            const cleared = await conversationCoordinator.current!.clear(
              generation,
              () => window.jarvis.clearConversationSelection());
            if (!cleared) {
              throw new Error("Conversation operation is stale.");
            }
          } catch (reason) {
            lastFailureReason = reason;
            throw reason;
          }
        },
        create: () => createConversationFor(generation, reason => {
          lastFailureReason = reason;
        }),
        isNotFound: isConversationNotFound
      });
      if (!isCurrentConversationOperation(generation)) {
        return false;
      }
      if (result.status === "retryable") {
        let connectionError = backendConnection.current.error;
        if (!connectionError
          && lastFailureReason !== undefined
          && projectDesktopActionFailure(lastFailureReason).code === "not_configured") {
          const snapshot = await window.jarvis.getBackendConnectionState().catch(() => undefined);
          if (snapshot && typeof snapshot === "object" && !Array.isArray(snapshot)) {
            const snapshotError = (snapshot as Record<string, unknown>).error;
            if (typeof snapshotError === "string" && snapshotError.trim().length > 0) {
              connectionError = snapshotError.trim();
            }
          }
          if (!isCurrentConversationOperation(generation)) {
            return false;
          }
        }
        startupSelectionRetry.current = result.conversationId;
        setError(startupConversationErrorMessage(lastFailureReason, connectionError));
        return false;
      }
      startupSelectionRetry.current = undefined;
      if (result.status === "restored") {
        if (!await disconnectControllerForConversationSwitch(generation, result.conversation.id)
          || !setActiveConversation(result.conversation, generation)) {
          return false;
        }
        conversationCoordinator.current!.markPersisted(result.conversation.id, generation);
      } else if (conversationRef.current?.id !== result.conversation.id
        && !await activateConversationAndPersist(result.conversation, generation)) {
        return false;
      } else if (conversationRef.current?.id !== result.conversation.id
        && !setActiveConversation(result.conversation, generation)) {
        return false;
      }
      return true;
    } catch (reason) {
      if (isCurrentConversationOperation(generation)) {
        setError(desktopActionMessage(reason));
      }
      return false;
    }
  }

  async function restoreConversationForStartup(): Promise<boolean> {
    if (shutdownStarted.current) {
      return false;
    }
    const generation = conversationCoordinator.current!.begin();
    return await conversationCoordinator.current!.track(
      () => restoreConversationForStartupOperation(generation));
  }

  async function connect(): Promise<void> {
    if (shutdownStarted.current) {
      throw new Error("Desktop shutdown is already in progress.");
    }
    await connectCore();
  }

  async function connectCore(): Promise<void> {
    setStatus("connecting");
    setError(undefined);
    setWakeState("standby");
    setMuted(true);
    setRemoteTrackCount(0);
    let ownedMediaStream: MediaStream | undefined;
    let nextController: DesktopRealtimeController | undefined;
    let conversationSelection: ConversationSelectionSnapshot | undefined;
    const ownsConversation = (): boolean => conversationSelection !== undefined
      && conversationCoordinator.current!.owns(
        conversationSelection,
        conversationRef.current?.id,
        shutdownStarted.current);
    const requireConversationOwnership = (): void => {
      if (!ownsConversation()) {
        throw new Error("Conversation selection changed.");
      }
    };
    try {
      await conversationCoordinator.current!.waitForLatest();
      if (shutdownStarted.current) {
        throw new Error("Desktop shutdown is already in progress.");
      }
      let activeConversation = conversationRef.current;
      if (!activeConversation || startupSelectionRetry.current !== undefined) {
        if (!await restoreConversationForStartup()) {
          setStatus("degraded");
          throw new Error("无法恢复会话，请稍后重试。");
        }
        activeConversation = conversationRef.current;
      }
      if (shutdownStarted.current) {
        throw new Error("Desktop shutdown is already in progress.");
      }
      if (!activeConversation) {
        setStatus("degraded");
        throw new Error("无法创建会话，请稍后重试。");
      }
      const conversationGeneration = conversationCoordinator.current!.currentGeneration;
      conversationSelection = conversationCoordinator.current!.capture(activeConversation.id);
      requireConversationOwnership();
      if (!conversationCoordinator.current!.isPersisted(activeConversation.id)
        && !await persistConversationSelection(activeConversation, conversationGeneration)) {
        throw new Error("会话选择暂未保存，请稍后重试。");
      }
      requireConversationOwnership();
      const activeDevice = device ?? deviceFrom(await window.jarvis.getDesktopDevice());
      requireConversationOwnership();
      setDevice(activeDevice);
      if (!desktopDeviceCanUseLocalAudio(activeDevice)) {
        throw new Error(desktopDeviceAudioLabel(activeDevice));
      }
      const liveRotationPolicy = await window.jarvisPhase9b?.getRealtimeRotationPolicy?.();
      requireConversationOwnership();
      const previousController = controller.current;
      if (previousController) {
        if (!await previousController.disconnect("reconnect")) {
          if (ownsConversation()) {
            setStatus(previousController.status);
            setError("旧 Realtime Session 的消息尚未保存，请先重试保存。");
          }
          throw new Error("旧 Realtime Session 的消息尚未保存，请先重试保存。");
        }
        requireConversationOwnership();
        if (controller.current === previousController) {
          controller.current = undefined;
        }
      }
      const secret = clientSecretFrom(await window.jarvis.createRealtimeClientSecret({
        conversationId: activeConversation.id,
        deviceId: activeDevice.deviceId,
        preferredVoice: null,
        idempotencyKey: crypto.randomUUID()
      }));
      requireConversationOwnership();
      ownedMediaStream = await requestApplicationAudioStream();
      requireConversationOwnership();
      const wakeWordDetector = createSherpaWakeWordDetector(window.jarvis, secret.wakeWord.keyword);
      const voice = secret.voice;
      let observedWakeState: DesktopRealtimeWakeState | undefined;
      let observedPersistenceRetryReason: DesktopRealtimePersistenceRetryReason | undefined;
      const statusController: { current?: DesktopRealtimeController } = {};
      const conversationId = activeConversation.id;
      nextController = new DesktopRealtimeController(
        activeConversation.id,
        {
          voiceTurns: {
            submit: async input => {
              requireConversationOwnership();
              const policy = voiceWorkspace.current;
              let attachmentIds = pendingAttachmentsRef.current.map(a => a.id);
              if (attachmentIds.length > 0) {
                setPendingAttachments([]);
              } else if (
                voiceAutoScreenRef.current
                && shouldAutoAttachScreenForVoice(input.text)
                && typeof window.jarvis.captureScreen === "function"
                && typeof window.jarvis.uploadAttachment === "function"
              ) {
                try {
                  const captured = await window.jarvis.captureScreen({ hideWindow: false });
                  if (captured.ok) {
                    const uploaded = await window.jarvis.uploadAttachment({
                      fileName: captured.fileName,
                      contentType: captured.contentType,
                      base64Data: captured.base64Data,
                      conversationId
                    }) as { id?: string };
                    if (uploaded?.id) {
                      attachmentIds = [uploaded.id];
                    }
                  } else if (captured.errorCode === "screen_permission_denied") {
                    setScreenPermissionDenied(true);
                  }
                } catch {
                  // Best-effort screen capture must never block voice turn submission.
                }
              }

              return window.jarvis.sendTextTurn!({
                conversationId, realtimeSessionId: input.sessionId, clientRequestId: input.itemId,
                text: input.text, idempotencyKey: input.itemId, preferredDeviceId: activeDevice.deviceId,
                allowedRoots: policy.workspaceRoot ? [policy.workspaceRoot] : [],
                allowWriteFiles: Boolean(policy.workspaceRoot) && policy.allowWriteFiles,
                allowRunCommands: Boolean(policy.workspaceRoot) && policy.allowRunCommands,
                allowNetwork: false,
                ...(attachmentIds.length > 0 ? { attachmentIds } : {})
              });
            },
            get: turnId => window.jarvis.getVoiceTurn(conversationId, turnId),
            changed: () => { if (ownsConversation()) void refreshActiveConversation(conversationId, conversationSelection!); },
            error: message => { if (ownsConversation()) setError(message); }
          },
          markConnected: input => window.jarvis.realtimeConnected(input),
          markEnded: input => window.jarvis.realtimeEnded(input),
          ingest: async input => {
            const result = await window.jarvis.ingestRealtimeEvents(input);
            if (!ownsConversation()) {
              return result;
            }
            const refreshed = await window.jarvis.getConversation(conversationId);
            if (ownsConversation()) {
              setActiveConversationFromBinding(
                conversationFrom(refreshed),
                conversationSelection!,
                conversationId);
            }
            return result;
          },
          delegateTask: async (input, idempotencyKey) => {
            const recordDelegateTaskIpc = (
              outcome: "start" | "success" | "error",
              lastErrorCategory: DesktopActionFailureCode = "unknown"
            ): void => {
              if (!ownsConversation()) {
                return;
              }
              setDelegateTaskIpcState(current => {
                if (!ownsConversation()) {
                  return current;
                }
                const previous = current.conversationId === conversationId
                  && current.bindingEpoch === conversationSelection!.bindingEpoch
                  ? current
                  : {
                      conversationId,
                      bindingEpoch: conversationSelection!.bindingEpoch,
                      startCount: 0,
                      successCount: 0,
                      errorCount: 0,
                      lastErrorCategory: "none" as const
                    };
                return {
                  ...previous,
                  startCount: outcome === "start"
                    ? boundedPhase9bCount(previous.startCount + 1)
                    : previous.startCount,
                  successCount: outcome === "success"
                    ? boundedPhase9bCount(previous.successCount + 1)
                    : previous.successCount,
                  errorCount: outcome === "error"
                    ? boundedPhase9bCount(previous.errorCount + 1)
                    : previous.errorCount,
                  lastErrorCategory: outcome === "error" ? lastErrorCategory : previous.lastErrorCategory
                };
              });
            };
            recordDelegateTaskIpc("start");
            let result: unknown;
            try {
              result = await window.jarvis.delegateTask({
                ...input,
                conversationId,
                idempotencyKey
              });
            } catch (reason) {
              let lastErrorCategory: DesktopActionFailureCode = "unknown";
              try {
                lastErrorCategory = desktopActionFailureFrom(reason).code;
              } catch {
                // Keep the original IPC rejection and expose only a fixed category.
              }
              recordDelegateTaskIpc("error", lastErrorCategory);
              throw reason;
            }
            recordDelegateTaskIpc("success");
            if (ownsConversation()) {
              await refreshFeed(conversationId);
            }
            return result;
          },
          getTaskStatus: async input => mapRealtimeTaskStatusResponse(
            await window.jarvis.getTaskStatus(input.taskId)),
          cancelTask: async (input, idempotencyKey) => mapRealtimeCancelResponse(
            await window.jarvis.cancelTask({
              taskId: input.taskId,
              idempotencyKey
            })),
          rememberFact: async (input, idempotencyKey) => window.jarvis.rememberFact({
            ...input,
            idempotencyKey
          })
        },
        (nextStatus, nextError) => {
          if (!ownsConversation()) {
            return;
          }
          const nextPersistenceRetryReason = statusController.current?.persistenceRetryReason;
          if (nextPersistenceRetryReason !== observedPersistenceRetryReason) {
            actionRunner.current!.reset("realtime-retry-persistence");
            observedPersistenceRetryReason = nextPersistenceRetryReason;
          }
          setPersistenceRetryReason(nextPersistenceRetryReason);
          setStatus(nextStatus);
          if (nextError) {
            setError(nextError);
          }
        },
        undefined,
        undefined,
        undefined,
        liveRotationPolicy?.rotationAfterMs,
        observation => {
          if (ownsConversation()) {
            setRemoteTrackCount(observation.remoteAudioTrackCount);
          }
        },
        window.jarvisPhase9b ? observation => {
          if (ownsConversation()) setDelegateWire({ selection: conversationSelection!, observation });
        } : undefined
      );
      statusController.current = nextController;
      nextController.setWakeAcknowledgementPlayer(
        window.jarvisPhase9b
          ? createBrowserWakeAcknowledgementPlayer()
          : nextController.createRealtimeWakeAcknowledgementPlayer()
      );
      nextController.setWakeWordDetector(wakeWordDetector, nextWakeState => {
        if (!ownsConversation()) {
          return;
        }
        if (nextWakeState === "error" && observedWakeState !== "error") {
          actionRunner.current!.reset("realtime-retry-wake");
        }
        observedWakeState = nextWakeState;
        setWakeState(nextWakeState);
        setMuted(nextWakeState !== "awake");
      });
      nextController.setRotationProvider(async () => {
        requireConversationOwnership();
        const nextSecret = clientSecretFrom(await window.jarvis.createRealtimeClientSecret({
          conversationId,
          deviceId: activeDevice.deviceId,
          preferredVoice: voice,
          idempotencyKey: crypto.randomUUID()
        }));
        requireConversationOwnership();
        return nextSecret;
      });
      requireConversationOwnership();
      controller.current = nextController;
      await nextController.connect({ ...secret, mediaStream: ownedMediaStream });
      requireConversationOwnership();
      ownedMediaStream = undefined;
    } catch (reason) {
      for (const track of ownedMediaStream?.getTracks() ?? []) {
        track.stop();
      }
      if (nextController !== undefined
        && (controller.current === nextController || nextController.realtimeSessionId !== undefined)) {
        try {
          await nextController.disconnect("conversation-switch");
        } catch {
          // The controller retains its bounded terminal retry state for the next user action.
        }
        if (controller.current === nextController) {
          controller.current = undefined;
        }
      }
      const staleConversation = conversationSelection !== undefined && !ownsConversation();
      if (staleConversation || shutdownStarted.current) {
        if (staleConversation && !shutdownStarted.current) {
          const currentController = controller.current;
          if (currentController === undefined
            || currentController.activeConversationId !== conversationSelection?.conversationId) {
            setStatus("disconnected");
            setPersistenceRetryReason(undefined);
          } else {
            setStatus(currentController.status);
          }
          throw createDesktopActionFailureError("retryable", "cancelled");
        }
        return;
      }
      setStatus("degraded");
      setError(desktopActionMessage(reason));
      throw reason instanceof Error ? reason : new Error("Realtime connection failed.");
    }
  }

  function requestConnect(): Promise<void> {
    const action = actionRunner.current!.get("realtime-connect");
    if (!connectGate.current!.isRunning && action?.status !== "retryable") {
      realtimeActionCycle.current!.begin();
    }
    return runAction("realtime-connect", () => connectGate.current!.run(connect)).catch(reason => {
      if (!isCancelledDesktopAction(reason)) {
        setError(desktopActionMessage(reason));
      }
    });
  }

  function requestDisconnect(): Promise<void> {
    return runAction("realtime-disconnect", () => disconnect()).catch(reason => {
      setError(desktopActionMessage(reason));
    });
  }

  async function disconnect(): Promise<void> {
    const activeController = controller.current;
    if (!activeController) {
      return;
    }

    try {
      if (await activeController.disconnect()) {
        controller.current = undefined;
        setRemoteTrackCount(0);
        setWakeState("standby");
        setMuted(true);
      } else {
        setError("消息尚未保存，Realtime Session 仍可重试。");
        throw new Error("消息尚未保存，Realtime Session 仍可重试。");
      }
    } catch (reason) {
      setError(desktopActionMessage(reason));
      throw reason instanceof Error ? reason : new Error("Realtime disconnect failed.");
    }
  }

  async function retryPersistence(): Promise<void> {
    const activeController = controller.current;
    if (!activeController) {
      return;
    }

    try {
      if (await activeController.retryPersistence()) {
        setError(undefined);
        if (activeController.status === "disconnected") {
          controller.current = undefined;
        }
      } else {
        const message = "消息仍未保存，请稍后重试。";
        setError(message);
        throw new Error(message);
      }
    } catch (reason) {
      setError(desktopActionMessage(reason));
      throw reason instanceof Error ? reason : new Error("Message persistence retry failed.");
    }
  }

  function requestRetryPersistence(): Promise<void> {
    return runAction("realtime-retry-persistence", () => retryPersistence()).catch(reason => {
      setError(desktopActionMessage(reason));
    });
  }

  async function retryWakeWord(): Promise<void> {
    const activeController = controller.current;
    if (!activeController) {
      return;
    }

    setError(undefined);
    try {
      await activeController.retryWakeWord();
    } catch (reason) {
      setError(desktopActionMessage(reason));
      throw reason instanceof Error
        ? reason
        : new Error("本地中文唤醒词检测不可用，请检查模型文件和麦克风权限后重试。");
    }
  }

  function requestRetryWakeWord(): Promise<void> {
    return runAction("realtime-retry-wake", () => retryWakeWord()).catch(reason => {
      setError(desktopActionMessage(reason));
    });
  }

  async function refreshRecentConversations(): Promise<void> {
    if (typeof window.jarvis.listConversations !== "function") {
      return;
    }
    try {
      const value = await window.jarvis.listConversations(20);
      if (typeof value !== "object" || value === null || !("items" in value) || !Array.isArray(value.items)) {
        return;
      }
      const items: ConversationSummaryItem[] = [];
      for (const entry of value.items) {
        if (typeof entry === "object" && entry !== null) {
          const item = entry as Record<string, unknown>;
          if (typeof item.id === "string" && item.id.trim().length > 0) {
            items.push({
              id: item.id,
              title: typeof item.title === "string" && item.title.trim().length > 0 ? item.title : "新对话",
              messageCount: typeof item.messageCount === "number" ? item.messageCount : 0
            });
          }
        }
      }
      setRecentConversations(items);
    } catch {
      // Listing conversations is a best-effort convenience enhancement.
    }
  }

  async function refreshEmailAccounts(): Promise<void> {
    if (typeof window.jarvis.listEmailAccounts !== "function") {
      return;
    }
    try {
      const value = await window.jarvis.listEmailAccounts();
      if (typeof value !== "object" || value === null || !("accounts" in value) || !Array.isArray(value.accounts)) {
        return;
      }
      const next: DesktopEmailAccount[] = [];
      for (const entry of value.accounts) {
        if (typeof entry !== "object" || entry === null) {
          continue;
        }
        const item = entry as Record<string, unknown>;
        const provider = item.provider === "outlook" || item.provider === "gmail" ? item.provider : undefined;
        if (!provider) {
          continue;
        }
        next.push({
          provider,
          connected: item.connected === true,
          oauthReady: item.oAuthReady === true || item.oauthReady === true,
          displayAddress: typeof item.displayAddress === "string" ? item.displayAddress : null,
          detail: typeof item.detail === "string" ? item.detail : null
        });
      }
      setEmailAccounts(next);
    } catch {
      // Email status refresh is best-effort and never blocks core chat or tasks.
    }
  }

  function applyEmailMonitorResponse(value: unknown): DesktopEmailMonitorSettings | undefined {
    if (typeof value !== "object" || value === null || !("enabled" in value)) {
      return undefined;
    }
    const item = value as Record<string, unknown>;
    const vipSenders = Array.isArray(item.vipSenders)
      ? item.vipSenders.filter((entry): entry is string => typeof entry === "string")
      : [];
    const importantKeywords = Array.isArray(item.importantKeywords)
      ? item.importantKeywords.filter((entry): entry is string => typeof entry === "string")
      : [];
    const parsed: DesktopEmailMonitorSettings = {
      enabled: item.enabled === true,
      intervalMinutes: typeof item.intervalMinutes === "number" ? item.intervalMinutes : 10,
      maxEmailsPerCheck: typeof item.maxEmailsPerCheck === "number" ? item.maxEmailsPerCheck : 15,
      useAiClassification: item.useAiClassification !== false,
      autoMarkReadOnList: item.autoMarkReadOnList !== false,
      vipSenders,
      importantKeywords,
      lastCheckedAtMs: typeof item.lastCheckedAtMs === "number" ? item.lastCheckedAtMs : null,
      lastSummary: typeof item.lastSummary === "string" ? item.lastSummary : null,
      lastError: typeof item.lastError === "string" ? item.lastError : null,
      connectedAccountCount: typeof item.connectedAccountCount === "number" ? item.connectedAccountCount : 0
    };
    setEmailMonitor(parsed);
    setVipInput(vipSenders.join(", "));
    setKeywordInput(importantKeywords.join(", "));
    return parsed;
  }

  async function refreshEmailMonitor(): Promise<void> {
    if (typeof window.jarvis.getEmailMonitor !== "function") {
      return;
    }
    try {
      const value = await window.jarvis.getEmailMonitor();
      applyEmailMonitorResponse(value);
    } catch {
      // Email monitor refresh is best-effort.
    }
  }

  async function saveEmailMonitorSettings(patch: Partial<DesktopEmailMonitorSettings>): Promise<void> {
    if (typeof window.jarvis.updateEmailMonitor !== "function" || !emailMonitor) {
      return;
    }
    setMonitorBusy(true);
    setMonitorNotice(undefined);
    try {
      const next = await window.jarvis.updateEmailMonitor({
        enabled: patch.enabled ?? emailMonitor.enabled,
        intervalMinutes: patch.intervalMinutes ?? emailMonitor.intervalMinutes,
        maxEmailsPerCheck: patch.maxEmailsPerCheck ?? emailMonitor.maxEmailsPerCheck,
        useAiClassification: patch.useAiClassification ?? emailMonitor.useAiClassification,
        autoMarkReadOnList: patch.autoMarkReadOnList ?? emailMonitor.autoMarkReadOnList,
        vipSenders: patch.vipSenders ?? emailMonitor.vipSenders,
        importantKeywords: patch.importantKeywords ?? emailMonitor.importantKeywords
      });
      applyEmailMonitorResponse(next);
      setMonitorNotice("定时巡检设置已保存。");
    } catch (reason) {
      const message = desktopActionMessage(reason);
      setMonitorNotice(`保存失败：${message}`);
      setError(message);
    } finally {
      setMonitorBusy(false);
    }
  }

  async function runEmailMonitorNow(): Promise<void> {
    if (typeof window.jarvis.runEmailMonitorNow !== "function") {
      return;
    }
    setMonitorBusy(true);
    setMonitorNotice("正在巡检已连接邮箱，请稍候…");
    try {
      const result = await window.jarvis.runEmailMonitorNow() as Record<string, unknown>;
      await refreshEmailMonitor();
      await refreshFeed(conversationRef.current?.id);
      const summary = typeof result?.summary === "string" ? result.summary : "已完成本次邮箱巡检。";
      setMonitorNotice(summary);
    } catch (reason) {
      const message = desktopActionMessage(reason);
      setMonitorNotice(`巡检失败：${message}`);
      setError(message);
    } finally {
      setMonitorBusy(false);
    }
  }

  async function connectEmailAccount(provider: "outlook" | "gmail"): Promise<void> {
    if (typeof window.jarvis.connectEmailAccount !== "function") {
      return;
    }
    const label = provider === "outlook" ? "Outlook" : "Gmail";
    const current = emailAccounts.find(account => account.provider === provider);
    if (current && !current.oauthReady) {
      setEmailNotice(`${label} 尚未配置应用级 OAuth ClientId，请先在后端配置 Email:${label}:ClientId 并重启后端。`);
      return;
    }
    setEmailBusyProvider(provider);
    setEmailNotice(undefined);
    setError(undefined);
    try {
      await window.jarvis.connectEmailAccount(provider);
      setEmailNotice(`已在浏览器打开 ${label} 授权页，完成登录后回到此处即可自动刷新状态。`);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setEmailBusyProvider(undefined);
    }
  }

  async function disconnectEmailAccount(provider: "outlook" | "gmail"): Promise<void> {
    if (typeof window.jarvis.disconnectEmailAccount !== "function") {
      return;
    }
    setEmailBusyProvider(provider);
    setEmailNotice(undefined);
    setError(undefined);
    try {
      await window.jarvis.disconnectEmailAccount(provider);
      await refreshEmailAccounts();
      setEmailNotice(`已断开 ${provider === "outlook" ? "Outlook" : "Gmail"} 邮箱连接。`);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setEmailBusyProvider(undefined);
    }
  }

  async function refreshMcpServers(): Promise<void> {
    if (typeof window.jarvis.listMcpServers !== "function") {
      return;
    }
    try {
      const response = await window.jarvis.listMcpServers() as { items?: SettingsMcpServer[] } | null;
      if (response && Array.isArray(response.items)) {
        setMcpServers(response.items);
      }
    } catch {
      // Ignore startup fetch errors until backend is connected.
    }
  }

  async function saveMcpServer(input: SettingsMcpUpsertInput): Promise<boolean> {
    setMcpBusy(true);
    setMcpNotice(undefined);
    try {
      if (input.serverId && typeof window.jarvis.updateMcpServer === "function") {
        await window.jarvis.updateMcpServer({
          serverId: input.serverId,
          name: input.name,
          transport: input.transport,
          enabled: input.enabled,
          command: input.command,
          args: input.args,
          env: input.env,
          endpointUrl: input.endpointUrl,
          headers: input.headers,
          toolPolicy: input.toolPolicy,
          timeoutSeconds: input.timeoutSeconds
        });
        setMcpNotice(`已更新 MCP 服务「${input.name}」。`);
      } else if (typeof window.jarvis.createMcpServer === "function") {
        await window.jarvis.createMcpServer({
          name: input.name,
          transport: input.transport,
          enabled: input.enabled,
          command: input.command,
          args: input.args,
          env: input.env,
          endpointUrl: input.endpointUrl,
          headers: input.headers,
          toolPolicy: input.toolPolicy,
          timeoutSeconds: input.timeoutSeconds
        });
        setMcpNotice(`已添加 MCP 服务「${input.name}」。`);
      }
      await refreshMcpServers();
      return true;
    } catch (reason) {
      setMcpNotice(`保存失败：${desktopActionMessage(reason)}`);
      return false;
    } finally {
      setMcpBusy(false);
    }
  }

  async function deleteMcpServer(serverId: string): Promise<void> {
    if (typeof window.jarvis.deleteMcpServer !== "function") {
      return;
    }
    setMcpBusy(true);
    setMcpNotice(undefined);
    try {
      await window.jarvis.deleteMcpServer(serverId);
      setMcpTestResults(prev => {
        const next = { ...prev };
        delete next[serverId];
        return next;
      });
      await refreshMcpServers();
      setMcpNotice("已删除该 MCP 服务。");
    } catch (reason) {
      setMcpNotice(`删除失败：${desktopActionMessage(reason)}`);
    } finally {
      setMcpBusy(false);
    }
  }

  async function testMcpServer(serverId: string): Promise<void> {
    if (typeof window.jarvis.testMcpServer !== "function") {
      return;
    }
    setMcpBusy(true);
    setMcpNotice(undefined);
    try {
      const result = await window.jarvis.testMcpServer(serverId) as SettingsMcpTestResult;
      setMcpTestResults(prev => ({ ...prev, [serverId]: result }));
      setMcpNotice(
        result.succeeded
          ? `连接成功：发现 ${result.tools.length} 个工具。`
          : `连接测试失败：${result.error ?? "未知错误"}`
      );
    } catch (reason) {
      setMcpNotice(`连接测试失败：${desktopActionMessage(reason)}`);
    } finally {
      setMcpBusy(false);
    }
  }

  async function refreshExternalActions(): Promise<void> {
    if (typeof window.jarvis.listExternalActions !== "function") {
      return;
    }
    try {
      const response = await window.jarvis.listExternalActions() as {
        items?: Array<{ id: string; actionKind: string; provider: string; summary: string; status: string; payloadJson?: string | null }>;
      } | null;
      if (response && Array.isArray(response.items)) {
        setExternalActions(response.items.filter(item => item.status === "pending"));
      }
    } catch {
      // Ignore startup fetch errors until backend is connected.
    }
  }

  function formatExternalActionPreview(payloadJson?: string | null): string | null {
    if (!payloadJson) {
      return null;
    }
    try {
      const parsed = JSON.parse(payloadJson) as Record<string, unknown>;
      if (typeof parsed.scriptContent === "string") {
        const secrets = Array.isArray(parsed.requiredSecrets) && parsed.requiredSecrets.length > 0
          ? `# Secrets: ${parsed.requiredSecrets.join(", ")}\n`
          : "";
        return `${secrets}${parsed.scriptContent}`;
      }
      return JSON.stringify(parsed, null, 2);
    } catch {
      return payloadJson;
    }
  }

  async function decideExternalAction(actionId: string, decision: "approve" | "reject", trustSkill = false): Promise<void> {
    const fn = decision === "approve" ? window.jarvis.approveExternalAction : window.jarvis.rejectExternalAction;
    if (typeof fn !== "function") {
      return;
    }
    setBusyExternalActionIds(prev => new Set(prev).add(actionId));
    try {
      if (decision === "approve" && window.jarvis.approveExternalAction) {
        await window.jarvis.approveExternalAction(actionId, trustSkill);
      } else {
        await fn(actionId);
      }
      await refreshExternalActions();
      if (trustSkill) {
        await refreshSkills();
      }
      await refreshFeed(conversationRef.current?.id);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setBusyExternalActionIds(prev => {
        const next = new Set(prev);
        next.delete(actionId);
        return next;
      });
    }
  }

  async function refreshRoutines(): Promise<void> {
    if (typeof window.jarvis.listRoutines !== "function") {
      return;
    }
    try {
      const response = await window.jarvis.listRoutines() as { items?: SettingsRoutineItem[] } | null;
      if (response && Array.isArray(response.items)) {
        setRoutines(response.items);
      }
    } catch {
      // Ignore startup fetch errors until backend is connected.
    }
  }

  async function saveRoutine(input: SettingsRoutineUpsertInput): Promise<boolean> {
    setRoutinesBusy(true);
    setRoutinesNotice(undefined);
    try {
      if (input.routineId && typeof window.jarvis.updateRoutine === "function") {
        await window.jarvis.updateRoutine({
          routineId: input.routineId,
          name: input.name,
          actionKind: input.actionKind,
          scheduleKind: input.scheduleKind,
          prompt: input.prompt,
          hourOfDay: input.hourOfDay,
          minuteOfHour: input.minuteOfHour,
          dayOfWeek: input.dayOfWeek,
          intervalMinutes: input.intervalMinutes,
          enabled: input.enabled
        });
        setRoutinesNotice(`已更新定时例程「${input.name}」。`);
      } else if (typeof window.jarvis.createRoutine === "function") {
        await window.jarvis.createRoutine({
          name: input.name,
          actionKind: input.actionKind,
          scheduleKind: input.scheduleKind,
          prompt: input.prompt,
          hourOfDay: input.hourOfDay,
          minuteOfHour: input.minuteOfHour,
          dayOfWeek: input.dayOfWeek,
          intervalMinutes: input.intervalMinutes,
          enabled: input.enabled
        });
        setRoutinesNotice(`已创建定时例程「${input.name}」。`);
      }
      await refreshRoutines();
      return true;
    } catch (reason) {
      setRoutinesNotice(`保存失败：${desktopActionMessage(reason)}`);
      return false;
    } finally {
      setRoutinesBusy(false);
    }
  }

  async function deleteRoutine(routineId: string): Promise<void> {
    if (typeof window.jarvis.deleteRoutine !== "function") {
      return;
    }
    setRoutinesBusy(true);
    setRoutinesNotice(undefined);
    try {
      await window.jarvis.deleteRoutine(routineId);
      await refreshRoutines();
      setRoutinesNotice("已删除该定时例程。");
    } catch (reason) {
      setRoutinesNotice(`删除失败：${desktopActionMessage(reason)}`);
    } finally {
      setRoutinesBusy(false);
    }
  }

  async function runRoutineNow(routineId: string): Promise<void> {
    if (typeof window.jarvis.runRoutineNow !== "function") {
      return;
    }
    setRoutinesBusy(true);
    setRoutinesNotice("正在执行定时例程…");
    try {
      const result = await window.jarvis.runRoutineNow(routineId) as { succeeded?: boolean; error?: string } | null;
      await refreshRoutines();
      await refreshFeed(conversationRef.current?.id);
      setRoutinesNotice(result?.succeeded ? "执行完成，已推送简报通知。" : `执行失败：${result?.error ?? "未知错误"}`);
    } catch (reason) {
      setRoutinesNotice(`执行失败：${desktopActionMessage(reason)}`);
    } finally {
      setRoutinesBusy(false);
    }
  }

  async function refreshMemoryFacts(query?: string): Promise<void> {
    if (typeof window.jarvis.listMemoryFacts !== "function") {
      return;
    }
    setMemoryBusy(true);
    try {
      const response = await window.jarvis.listMemoryFacts(query) as { items?: SettingsMemoryItem[] } | null;
      if (response && Array.isArray(response.items)) {
        setMemoryFacts(response.items);
      }
    } catch {
      // Ignore startup fetch errors until backend is connected.
    } finally {
      setMemoryBusy(false);
    }
  }

  async function retractMemoryFact(memoryId: string): Promise<void> {
    if (typeof window.jarvis.retractMemoryFact !== "function") {
      return;
    }
    setMemoryBusy(true);
    try {
      await window.jarvis.retractMemoryFact(memoryId);
      await refreshMemoryFacts(memoryQuery);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setMemoryBusy(false);
    }
  }

  async function refreshKnowledge(): Promise<void> {
    if (
      typeof window.jarvis.getKnowledgeStatus !== "function"
      || typeof window.jarvis.listKnowledgeDocuments !== "function"
      || typeof window.jarvis.listKnowledgeFolders !== "function"
    ) {
      return;
    }
    setKnowledgeBusy(true);
    try {
      const [statusRes, docsRes, foldersRes] = await Promise.all([
        window.jarvis.getKnowledgeStatus() as Promise<SettingsKnowledgeStatus | null>,
        window.jarvis.listKnowledgeDocuments({ limit: 100 }) as Promise<{ items?: SettingsKnowledgeDocument[] } | null>,
        window.jarvis.listKnowledgeFolders() as Promise<{ items?: SettingsKnowledgeFolder[] } | null>
      ]);
      if (statusRes) {
        setKnowledgeStatus(statusRes);
      }
      if (docsRes && Array.isArray(docsRes.items)) {
        setKnowledgeDocuments(docsRes.items);
      }
      if (foldersRes && Array.isArray(foldersRes.items)) {
        setKnowledgeFolders(foldersRes.items);
      }
    } catch {
      // Ignore startup fetch errors until backend is connected.
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function reindexKnowledge(): Promise<void> {
    if (typeof window.jarvis.reindexKnowledge !== "function") {
      return;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      const result = await window.jarvis.reindexKnowledge() as { detail?: string } | null;
      await refreshKnowledge();
      setKnowledgeNotice(result?.detail ?? "向量索引补全完成。");
    } catch (reason) {
      setKnowledgeNotice(`索引失败：${desktopActionMessage(reason)}`);
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function searchKnowledge(query: string, sourceKind?: string | null): Promise<void> {
    if (typeof window.jarvis.searchKnowledge !== "function" || !query.trim()) {
      return;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      const result = await window.jarvis.searchKnowledge({
        query: query.trim(),
        topK: 8,
        sourceKind: sourceKind ?? null
      }) as { searchMode?: string; hits?: SettingsKnowledgeSearchHit[] } | null;
      setKnowledgeSearchMode(result?.searchMode ?? null);
      setKnowledgeSearchHits(Array.isArray(result?.hits) ? result.hits : []);
    } catch (reason) {
      setKnowledgeNotice(`检索失败：${desktopActionMessage(reason)}`);
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function saveKnowledgeNote(input: SettingsKnowledgeNoteUpsertInput): Promise<boolean> {
    if (typeof window.jarvis.createKnowledgeNote !== "function") {
      return false;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      if (input.documentId && typeof window.jarvis.updateKnowledgeNote === "function") {
        await window.jarvis.updateKnowledgeNote({
          documentId: input.documentId,
          title: input.title,
          content: input.content,
          tags: input.tags
        });
      } else {
        await window.jarvis.createKnowledgeNote({
          title: input.title,
          content: input.content,
          tags: input.tags
        });
      }
      await refreshKnowledge();
      setKnowledgeNotice(`笔记「${input.title}」已保存到知识库。`);
      return true;
    } catch (reason) {
      setKnowledgeNotice(`保存失败：${desktopActionMessage(reason)}`);
      return false;
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function uploadKnowledgeDocument(input: SettingsKnowledgeUploadInput): Promise<boolean> {
    if (typeof window.jarvis.uploadKnowledgeDocument !== "function") {
      return false;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      await window.jarvis.uploadKnowledgeDocument(input);
      await refreshKnowledge();
      setKnowledgeNotice(`文档「${input.fileName}」已上传并完成索引。`);
      return true;
    } catch (reason) {
      setKnowledgeNotice(`上传失败：${desktopActionMessage(reason)}`);
      return false;
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function deleteKnowledgeDocument(documentId: string): Promise<void> {
    if (typeof window.jarvis.deleteKnowledgeDocument !== "function") {
      return;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      await window.jarvis.deleteKnowledgeDocument(documentId);
      await refreshKnowledge();
    } catch (reason) {
      setKnowledgeNotice(`删除失败：${desktopActionMessage(reason)}`);
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function saveKnowledgeFolder(input: SettingsKnowledgeFolderUpsertInput): Promise<boolean> {
    if (typeof window.jarvis.createKnowledgeFolder !== "function") {
      return false;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      if (input.sourceId && typeof window.jarvis.updateKnowledgeFolder === "function") {
        await window.jarvis.updateKnowledgeFolder({
          sourceId: input.sourceId,
          name: input.name,
          rootPath: input.rootPath,
          includeExtensions: input.includeExtensions,
          enabled: input.enabled,
          autoSyncIntervalMinutes: input.autoSyncIntervalMinutes
        });
      } else {
        await window.jarvis.createKnowledgeFolder({
          name: input.name,
          rootPath: input.rootPath,
          includeExtensions: input.includeExtensions,
          enabled: input.enabled,
          autoSyncIntervalMinutes: input.autoSyncIntervalMinutes
        });
      }
      await refreshKnowledge();
      setKnowledgeNotice(`目录源「${input.name}」已保存。`);
      return true;
    } catch (reason) {
      setKnowledgeNotice(`保存目录失败：${desktopActionMessage(reason)}`);
      return false;
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function deleteKnowledgeFolder(sourceId: string): Promise<void> {
    if (typeof window.jarvis.deleteKnowledgeFolder !== "function") {
      return;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      await window.jarvis.deleteKnowledgeFolder(sourceId);
      await refreshKnowledge();
    } catch (reason) {
      setKnowledgeNotice(`删除目录失败：${desktopActionMessage(reason)}`);
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function syncKnowledgeFolder(sourceId: string): Promise<void> {
    if (typeof window.jarvis.syncKnowledgeFolder !== "function") {
      return;
    }
    setKnowledgeBusy(true);
    setKnowledgeNotice(undefined);
    try {
      const result = await window.jarvis.syncKnowledgeFolder(sourceId) as { summary?: string } | null;
      await refreshKnowledge();
      setKnowledgeNotice(result?.summary ?? "目录同步完成。");
    } catch (reason) {
      setKnowledgeNotice(`同步失败：${desktopActionMessage(reason)}`);
    } finally {
      setKnowledgeBusy(false);
    }
  }

  async function pickKnowledgeFolderPath(): Promise<string | undefined> {
    if (typeof window.jarvis.selectWorkspaceDirectory !== "function") {
      return undefined;
    }
    const picked = await window.jarvis.selectWorkspaceDirectory();
    return picked && !picked.canceled ? picked.path : undefined;
  }

  async function refreshProjectProfiles(): Promise<void> {
    if (typeof window.jarvis.listProjectProfiles !== "function") {
      return;
    }
    try {
      const response = await window.jarvis.listProjectProfiles() as { items?: SettingsProjectProfileItem[] } | null;
      if (response && Array.isArray(response.items)) {
        setProjectProfiles(response.items);
        if (!workspaceRoot) {
          const def = response.items.find(p => p.isDefault);
          if (def) {
            setWorkspaceRoot(def.rootPath);
            setAllowWriteFiles(def.allowWriteFiles);
            setAllowRunCommands(def.allowRunCommands);
          }
        }
      }
    } catch {
      // Ignore startup fetch errors until backend is connected.
    }
  }

  async function saveProjectProfile(input: SettingsProjectProfileUpsertInput): Promise<boolean> {
    setProjectProfilesBusy(true);
    setProjectProfilesNotice(undefined);
    try {
      if (input.profileId && typeof window.jarvis.updateProjectProfile === "function") {
        await window.jarvis.updateProjectProfile({
          profileId: input.profileId,
          name: input.name,
          rootPath: input.rootPath,
          description: input.description,
          allowWriteFiles: input.allowWriteFiles,
          allowRunCommands: input.allowRunCommands,
          allowNetwork: input.allowNetwork,
          isDefault: input.isDefault
        });
        setProjectProfilesNotice(`已更新项目预设「${input.name}」。`);
      } else if (typeof window.jarvis.createProjectProfile === "function") {
        await window.jarvis.createProjectProfile({
          name: input.name,
          rootPath: input.rootPath,
          description: input.description,
          allowWriteFiles: input.allowWriteFiles,
          allowRunCommands: input.allowRunCommands,
          allowNetwork: input.allowNetwork,
          isDefault: input.isDefault
        });
        setProjectProfilesNotice(`已添加项目预设「${input.name}」。`);
      }
      await refreshProjectProfiles();
      return true;
    } catch (reason) {
      setProjectProfilesNotice(`保存失败：${desktopActionMessage(reason)}`);
      return false;
    } finally {
      setProjectProfilesBusy(false);
    }
  }

  async function deleteProjectProfile(profileId: string): Promise<void> {
    if (typeof window.jarvis.deleteProjectProfile !== "function") {
      return;
    }
    setProjectProfilesBusy(true);
    setProjectProfilesNotice(undefined);
    try {
      await window.jarvis.deleteProjectProfile(profileId);
      await refreshProjectProfiles();
      setProjectProfilesNotice("已删除该项目预设。");
    } catch (reason) {
      setProjectProfilesNotice(`删除失败：${desktopActionMessage(reason)}`);
    } finally {
      setProjectProfilesBusy(false);
    }
  }

  function applyProjectProfile(profile: SettingsProjectProfileItem): void {
    setWorkspaceRoot(profile.rootPath);
    setAllowWriteFiles(profile.allowWriteFiles);
    setAllowRunCommands(profile.allowRunCommands);
    setProjectProfilesNotice(`已切换当前工作区为「${profile.name}」（${profile.rootPath}）。`);
  }

  async function uploadAttachmentBase64(input: {
    fileName: string;
    contentType: string;
    base64Data: string;
  }): Promise<void> {
    if (typeof window.jarvis.uploadAttachment !== "function") {
      return;
    }
    setAttachmentUploading(true);
    setError(undefined);
    try {
      const uploaded = await window.jarvis.uploadAttachment({
        fileName: input.fileName || "pasted-image.png",
        contentType: input.contentType || "application/octet-stream",
        base64Data: input.base64Data,
        conversationId: conversationRef.current?.id ?? null
      }) as { id: string; fileName: string; contentType: string; isImage: boolean };
      setPendingAttachments(prev => [...prev.slice(-7), {
        id: uploaded.id,
        fileName: uploaded.fileName,
        contentType: uploaded.contentType,
        isImage: uploaded.isImage,
        ...(uploaded.isImage && input.base64Data.startsWith("data:image/") ? { previewDataUrl: input.base64Data } : {})
      }]);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setAttachmentUploading(false);
    }
  }

  async function uploadAttachmentFile(file: File): Promise<void> {
    if (typeof window.jarvis.uploadAttachment !== "function") {
      return;
    }
    const dataUrl = await new Promise<string>((resolveRead, rejectRead) => {
      const reader = new FileReader();
      reader.onload = () => resolveRead(typeof reader.result === "string" ? reader.result : "");
      reader.onerror = () => rejectRead(new Error("读取附件失败"));
      reader.readAsDataURL(file);
    });
    await uploadAttachmentBase64({
      fileName: file.name || "pasted-image.png",
      contentType: file.type || "application/octet-stream",
      base64Data: dataUrl
    });
  }

  function handleCaptureError(errorCode?: string): void {
    if (errorCode === "screen_permission_denied") {
      setScreenPermissionDenied(true);
      setError("需要 macOS 屏幕录制权限才能截取屏幕或窗口，请在系统设置中授权后重试。");
      return;
    }
    setError("截屏失败，请确认屏幕或窗口可用后重试。");
  }

  async function captureScreenNow(sourceId?: string): Promise<void> {
    if (typeof window.jarvis.captureScreen !== "function") {
      return;
    }
    setCaptureBusy(true);
    setCapturePickerOpen(false);
    setScreenPermissionDenied(false);
    setError(undefined);
    try {
      const result = await window.jarvis.captureScreen({
        ...(sourceId ? { sourceId } : {}),
        hideWindow: !sourceId
      });
      if (!result.ok) {
        handleCaptureError(result.errorCode);
        return;
      }
      await uploadAttachmentBase64({
        fileName: result.fileName,
        contentType: result.contentType,
        base64Data: result.base64Data
      });
      composerInputRef.current?.focus();
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setCaptureBusy(false);
    }
  }

  async function openCaptureSourcePicker(): Promise<void> {
    if (typeof window.jarvis.listCaptureSources !== "function") {
      return;
    }
    setCaptureBusy(true);
    setScreenPermissionDenied(false);
    setError(undefined);
    try {
      const result = await window.jarvis.listCaptureSources();
      if (!result.ok) {
        handleCaptureError(result.errorCode);
        return;
      }
      setCaptureSources(result.sources);
      setCapturePickerOpen(true);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      setCaptureBusy(false);
    }
  }

  async function refreshShortcuts(): Promise<void> {
    if (typeof window.jarvis.getShortcuts !== "function") {
      return;
    }
    setShortcutBusy(true);
    try {
      const next = await window.jarvis.getShortcuts();
      setShortcutStatus(next);
    } catch (reason) {
      setShortcutNotice(desktopActionMessage(reason));
    } finally {
      setShortcutBusy(false);
    }
  }

  async function saveShortcuts(input: SettingsShortcutUpdateInput): Promise<boolean> {
    if (typeof window.jarvis.updateShortcuts !== "function") {
      return false;
    }
    setShortcutBusy(true);
    setShortcutNotice(undefined);
    try {
      const next = await window.jarvis.updateShortcuts(input);
      setShortcutStatus(next);
      const anyFailed = next.config.enabled && (
        !next.registered.toggleWindow
        || !next.registered.captureScreen
        || !next.registered.pasteClipboard
      );
      setShortcutNotice(
        anyFailed
          ? "快捷键已保存，但部分组合键可能与其他应用冲突未能注册。"
          : "全局快捷键已保存并生效。"
      );
      return true;
    } catch (reason) {
      setShortcutNotice(desktopActionMessage(reason));
      return false;
    } finally {
      setShortcutBusy(false);
    }
  }

  async function openScreenRecordingSettings(): Promise<void> {
    if (typeof window.jarvis.openScreenRecordingSettings !== "function") {
      return;
    }
    try {
      await window.jarvis.openScreenRecordingSettings();
    } catch {
      // Best-effort OS settings launch.
    }
  }

  async function refreshSkills(): Promise<void> {
    if (typeof window.jarvis.listSkills !== "function") {
      return;
    }
    setSkillsBusy(true);
    try {
      const response = await window.jarvis.listSkills() as { items?: SettingsSkillItem[] };
      setSkills(response.items ?? []);
    } catch (reason) {
      setSkillsNotice(desktopActionMessage(reason));
    } finally {
      setSkillsBusy(false);
    }
  }

  async function saveSkill(input: SettingsSkillUpsertInput): Promise<boolean> {
    setSkillsBusy(true);
    setSkillsNotice(undefined);
    try {
      if (input.skillId && typeof window.jarvis.updateSkill === "function") {
        await window.jarvis.updateSkill({
          skillId: input.skillId,
          slug: input.slug,
          title: input.title,
          description: input.description,
          instructionsMarkdown: input.instructionsMarkdown,
          runtimeKind: input.runtimeKind,
          scriptContent: input.scriptContent,
          requiredSecrets: input.requiredSecrets,
          trustMode: input.trustMode,
          enabled: input.enabled
        });
      } else if (typeof window.jarvis.createSkill === "function") {
        await window.jarvis.createSkill(input);
      }
      await refreshSkills();
      setSkillsNotice(`技能「${input.title}」已保存。`);
      return true;
    } catch (reason) {
      setSkillsNotice(desktopActionMessage(reason));
      return false;
    } finally {
      setSkillsBusy(false);
    }
  }

  async function deleteSkill(skillId: string): Promise<void> {
    if (typeof window.jarvis.deleteSkill !== "function") {
      return;
    }
    setSkillsBusy(true);
    setSkillsNotice(undefined);
    try {
      await window.jarvis.deleteSkill(skillId);
      await refreshSkills();
      setSkillsNotice("技能已删除。");
    } catch (reason) {
      setSkillsNotice(desktopActionMessage(reason));
    } finally {
      setSkillsBusy(false);
    }
  }

  async function runSkillNow(skillId: string): Promise<void> {
    if (typeof window.jarvis.runSkill !== "function") {
      return;
    }
    setSkillsBusy(true);
    setSkillsNotice(undefined);
    try {
      const result = await window.jarvis.runSkill({ skillId }) as SettingsSkillRunResult;
      setSkillRunResults(prev => ({ ...prev, [skillId]: result }));
      await refreshSkills();
    } catch (reason) {
      setSkillsNotice(desktopActionMessage(reason));
    } finally {
      setSkillsBusy(false);
    }
  }

  async function refreshSecrets(): Promise<void> {
    if (typeof window.jarvis.listSecrets !== "function") {
      return;
    }
    setSecretsBusy(true);
    try {
      const response = await window.jarvis.listSecrets() as { items?: SettingsSecretItem[] };
      setSecrets(response.items ?? []);
    } catch (reason) {
      setSecretsNotice(desktopActionMessage(reason));
    } finally {
      setSecretsBusy(false);
    }
  }

  async function saveSecret(input: SettingsSecretUpsertInput): Promise<boolean> {
    if (typeof window.jarvis.upsertSecret !== "function") {
      return false;
    }
    setSecretsBusy(true);
    setSecretsNotice(undefined);
    try {
      await window.jarvis.upsertSecret(input);
      await refreshSecrets();
      setSecretsNotice(`密钥「${input.name}」已加密保存。`);
      return true;
    } catch (reason) {
      setSecretsNotice(desktopActionMessage(reason));
      return false;
    } finally {
      setSecretsBusy(false);
    }
  }

  async function deleteSecret(name: string): Promise<void> {
    if (typeof window.jarvis.deleteSecret !== "function") {
      return;
    }
    setSecretsBusy(true);
    setSecretsNotice(undefined);
    try {
      await window.jarvis.deleteSecret(name);
      await refreshSecrets();
      setSecretsNotice(`密钥「${name}」已删除。`);
    } catch (reason) {
      setSecretsNotice(desktopActionMessage(reason));
    } finally {
      setSecretsBusy(false);
    }
  }

  async function removePendingAttachment(attachmentId: string): Promise<void> {
    setPendingAttachments(prev => prev.filter(item => item.id !== attachmentId));
    if (typeof window.jarvis.deleteAttachment === "function") {
      try {
        await window.jarvis.deleteAttachment(attachmentId);
      } catch {
        // Best-effort cleanup.
      }
    }
  }

  async function handleComposerPaste(event: React.ClipboardEvent<HTMLInputElement>): Promise<void> {
    const items = event.clipboardData?.items;
    if (items) {
      for (const item of Array.from(items)) {
        if (item.kind === "file" && item.type.startsWith("image/")) {
          const file = item.getAsFile();
          if (file) {
            event.preventDefault();
            await uploadAttachmentFile(file);
            return;
          }
        }
      }
      const hasText = event.clipboardData?.getData("text/plain");
      if (hasText && hasText.length > 0) {
        return;
      }
    }

    if (typeof window.jarvis.readClipboardPayload === "function") {
      const payload = await window.jarvis.readClipboardPayload();
      if (payload.kind === "image") {
        event.preventDefault();
        await uploadAttachmentBase64({
          fileName: payload.fileName,
          contentType: payload.contentType,
          base64Data: payload.base64Data
        });
      }
    }
  }

  async function pasteClipboardContext(): Promise<void> {
    if (typeof window.jarvis.readClipboardPayload === "function") {
      try {
        const payload = await window.jarvis.readClipboardPayload();
        if (payload.kind === "image") {
          await uploadAttachmentBase64({
            fileName: payload.fileName,
            contentType: payload.contentType,
            base64Data: payload.base64Data
          });
          if (payload.text && payload.text.trim().length > 0) {
            setDraft(prev => prev.trim().length > 0 ? prev : payload.text!.trim());
          }
          composerInputRef.current?.focus();
          return;
        }
        if (payload.kind === "text" && payload.text.trim().length > 0) {
          setDraft(prev => prev.trim().length > 0 ? `${prev}\n\n${payload.text.trim()}` : payload.text.trim());
          composerInputRef.current?.focus();
          return;
        }
      } catch (reason) {
        setError(desktopActionMessage(reason));
        return;
      }
    }

    if (typeof window.jarvis.readClipboardText !== "function") {
      return;
    }
    try {
      const { text } = await window.jarvis.readClipboardText();
      if (text && text.trim().length > 0) {
        setDraft(prev => prev.trim().length > 0 ? `${prev}\n\n${text.trim()}` : text.trim());
      }
    } catch (reason) {
      setError(desktopActionMessage(reason));
    }
  }

  useEffect(() => {
    void refreshEmailAccounts();
    void refreshEmailMonitor();
    void refreshMcpServers();
    void refreshExternalActions();
    void refreshRoutines();
    void refreshMemoryFacts();
    void refreshKnowledge();
    void refreshProjectProfiles();
    void refreshShortcuts();
    void refreshSkills();
    void refreshSecrets();
    const handleFocus = (): void => {
      void refreshEmailAccounts();
      void refreshEmailMonitor();
      void refreshShortcuts();
    };
    window.addEventListener("focus", handleFocus);
    const unsubscribeQuickAction = typeof window.jarvis.onQuickAction === "function"
      ? window.jarvis.onQuickAction(payload => {
        setActiveView("workspace");
        setActiveNav("assistant");
        if (payload.action === "focusComposer") {
          requestAnimationFrame(() => composerInputRef.current?.focus());
          return;
        }
        if (payload.action === "pasteClipboard") {
          void pasteClipboardContext();
          return;
        }
        if (payload.action === "captureError") {
          handleCaptureError(payload.errorCode);
          return;
        }
        if (payload.action === "attachCapturedImage" && payload.base64Data) {
          setScreenPermissionDenied(false);
          void uploadAttachmentBase64({
            fileName: payload.fileName ?? "screenshot.png",
            contentType: payload.contentType ?? "image/png",
            base64Data: payload.base64Data
          }).then(() => {
            requestAnimationFrame(() => composerInputRef.current?.focus());
          });
        }
      })
      : undefined;
    return () => {
      window.removeEventListener("focus", handleFocus);
      unsubscribeQuickAction?.();
    };
  }, []);

  async function selectWorkspaceDirectory(): Promise<void> {
    if (typeof window.jarvis.selectWorkspaceDirectory !== "function") {
      return;
    }
    try {
      const result = await window.jarvis.selectWorkspaceDirectory();
      if (!result.canceled && typeof result.path === "string" && result.path.trim().length > 0) {
        setWorkspaceRoot(result.path.trim());
      }
    } catch (reason) {
      setError(desktopActionMessage(reason));
    }
  }

  async function sendTyped(overrideText?: string): Promise<void> {
    const isDirectPrompt = typeof overrideText === "string";
    const rawText = (isDirectPrompt ? overrideText : draft).trim();
    const sentAttachmentIds = !isDirectPrompt ? pendingAttachments.map(a => a.id) : [];
    const text = rawText || (sentAttachmentIds.length > 0 ? "请分析这张截图/附件，说明关键信息并给出处理建议。" : "");
    if (!text || textTurnInFlight) {
      return;
    }

    let activeConversation = conversationRef.current ?? conversation;
    if (!activeConversation) {
      if (!isDirectPrompt) {
        return;
      }
      activeConversation = await createConversation();
      if (!activeConversation) {
        return;
      }
    }

    const activeController = controller.current;
    const conversationSelection = conversationCoordinator.current!.capture(activeConversation.id);
    const ownsActiveConversation = (): boolean => conversationCoordinator.current!.owns(
      conversationSelection,
      conversationRef.current?.id,
      shutdownStarted.current);

    // Route normal typed messages directly to the backend MAF Agent Harness (with email/task/memory tools).
    // Preserve the Realtime typed-fixture path only during explicit Phase 9B live observation.
    const preferRealtimeTypedFixture = Boolean(window.jarvisPhase9b);
    if (preferRealtimeTypedFixture
      && canSendRealtimeText(status, connectGate.current?.isRunning ?? false)
      && activeController
      && activeController.activeConversationId === activeConversation.id
      && ownsActiveConversation()) {
      if (!isDirectPrompt) {
        setDraft("");
      }

      const persistTyped = async (persistedText: string): Promise<void> => {
        await window.jarvis.addTypedMessage({
          conversationId: activeConversation.id,
          clientRequestId: crypto.randomUUID(),
          text: persistedText,
          realtimeSessionId: activeController.realtimeSessionId,
          idempotencyKey: crypto.randomUUID()
        });
        if (!ownsActiveConversation()) {
          return;
        }
        const refreshed = await window.jarvis.getConversation(activeConversation.id);
        if (ownsActiveConversation()) {
          setActiveConversationFromBinding(
            conversationFrom(refreshed),
            conversationSelection,
            activeConversation.id);
        }
      };

      try {
        await activeController.sendTyped(text, persistTyped);
      } catch (reason) {
        if (ownsActiveConversation()) {
          setError(desktopActionMessage(reason));
        }
      }
      return;
    }

    if (!ownsActiveConversation()) return;
    if (typeof window.jarvis.sendTextTurn !== "function") {
      setError("后端 Agent 尚未就绪，请检查后端连接。");
      return;
    }

    const scrollConversationToBottom = (): void => {
      requestAnimationFrame(() => {
        const scroller = conversationScrollRef.current;
        if (scroller) {
          scroller.scrollTop = scroller.scrollHeight;
        }
      });
    };

    const sentAtMs = Date.now();
    if (!isDirectPrompt) {
      setDraft("");
      setPendingAttachments([]);
    }
    setError(undefined);
    setPendingNowMs(sentAtMs);
    setReplyStream(undefined);
    setPendingTurn({
      conversationId: activeConversation.id,
      userMessageId: crypto.randomUUID(),
      text,
      sentAtMs
    });
    setTextTurnInFlight(true);
    textTurnInFlightRef.current = true;
    scrollConversationToBottom();
    try {
      await window.jarvis.sendTextTurn({
        conversationId: activeConversation.id,
        clientRequestId: crypto.randomUUID(),
        text,
        preferredDeviceId: device?.deviceId ?? null,
        allowedRoots: workspaceRoot ? [workspaceRoot] : [],
        allowWriteFiles: Boolean(workspaceRoot) && allowWriteFiles,
        allowRunCommands: Boolean(workspaceRoot) && allowRunCommands,
        allowNetwork: false,
        ...(sentAttachmentIds.length > 0 ? { attachmentIds: sentAttachmentIds } : {}),
        idempotencyKey: crypto.randomUUID()
      });
      if (!ownsActiveConversation()) {
        return;
      }
      const refreshed = await window.jarvis.getConversation(activeConversation.id);
      if (ownsActiveConversation()) {
        setPendingTurn(undefined);
        setActiveConversationFromBinding(
          conversationFrom(refreshed),
          conversationSelection,
          activeConversation.id);
        scrollConversationToBottom();
      }
      await refreshFeed(activeConversation.id);
      await refreshRecentConversations();
    } catch (reason) {
      if (ownsActiveConversation()) {
        setPendingTurn(undefined);
        if (!isDirectPrompt) {
          setDraft(current => (current.trim().length === 0 ? text : current));
        }
        setError(desktopActionMessage(reason));
        // A failed turn stays in the conversation as a failed reply; show it instead of a silent gap.
        void refreshActiveConversation(activeConversation.id, conversationSelection);
      }
    } finally {
      setPendingTurn(current => (current?.conversationId === activeConversation.id ? undefined : current));
      setTextTurnInFlight(false);
      textTurnInFlightRef.current = false;
    }
  }

  async function resolveApproval(approvalId: string, decision: "approve" | "deny"): Promise<void> {
    const current = approvalFeed.current;
    if (!current || !approvalCoordinator.current.begin(approvalId)) {
      return;
    }
    clearOppositeApprovalRetryable(actionRunner.current!, approvalId, decision);
    setResolvingApprovalIds(previous => new Set(previous).add(approvalId));
    setError(undefined);
    try {
      await runAction(`approval-${decision}:${approvalId}`, async () => {
        if (decision === "approve") {
          return current.approveOnce(approvalId);
        }
        return current.deny(approvalId);
      });
      setApprovals(current.approvals);
      await refreshFeed(conversation?.id);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    } finally {
      approvalCoordinator.current.end(approvalId);
      setResolvingApprovalIds(previous => {
        const next = new Set(previous);
        next.delete(approvalId);
        return next;
      });
    }
  }

  async function cancelTask(taskId: string): Promise<void> {
    const currentFeed = feed.current;
    const conversationId = activeConversationId.current;
    if (!currentFeed || conversationId === undefined) {
      return;
    }
    const feedBinding = currentFeed.captureConversationBinding();
    if (feedBinding.conversationId !== conversationId
      || !currentFeed.hasTask(taskId, feedBinding)) {
      return;
    }
    const actionKey = `task-cancel:${taskId}`;
    setError(undefined);
    try {
      await runAction(actionKey, idempotencyKey => window.jarvis.cancelTask({
        taskId,
        idempotencyKey
      }));
      if (feed.current === currentFeed
        && activeConversationId.current === conversationId
        && currentFeed.isCurrentConversationBinding(feedBinding)) {
        await refreshFeed(conversationId);
      }
    } catch (reason) {
      setError(desktopActionMessage(reason));
    }
  }

  async function acknowledgeNotification(notificationId: string): Promise<void> {
    const current = feed.current;
    if (!current) {
      return;
    }
    try {
      await runAction(`notification-acknowledge:${notificationId}`, () => current.acknowledge(notificationId));
      setNotifications(current.notifications);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    }
  }

  async function readNotification(notificationId: string): Promise<void> {
    const current = feed.current;
    if (!current) {
      return;
    }
    try {
      await runAction(`notification-read:${notificationId}`, () => current.read(notificationId));
      setNotifications(current.notifications);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    }
  }

  async function dismissNotification(notificationId: string): Promise<void> {
    const current = feed.current;
    if (!current) {
      return;
    }
    try {
      await runAction(`notification-dismiss:${notificationId}`, () => current.dismiss(notificationId));
      setNotifications(current.notifications);
    } catch (reason) {
      setError(desktopActionMessage(reason));
    }
  }

  const resolvedTheme: "dark" | "light" = themePreference === "system"
    ? (systemDark ? "dark" : "light")
    : themePreference;

  useEffect(() => {
    const media = window.matchMedia?.("(prefers-color-scheme: dark)");
    if (!media) {
      return;
    }
    const listener = (event: MediaQueryListEvent): void => setSystemDark(event.matches);
    media.addEventListener("change", listener);
    return () => media.removeEventListener("change", listener);
  }, []);

  useEffect(() => {
    document.documentElement.dataset.theme = resolvedTheme;
  }, [resolvedTheme]);

  useEffect(() => {
    if (!pendingTurn) {
      return;
    }
    setPendingNowMs(Date.now());
    const timer = window.setInterval(() => {
      setPendingNowMs(Date.now());
    }, 1000);
    return () => window.clearInterval(timer);
  }, [pendingTurn]);

  const updateThemePreference = (next: ThemePreference): void => {
    setThemePreference(next);
    try {
      window.localStorage.setItem(THEME_STORAGE_KEY, next);
    } catch {
      // Ignore storage access errors.
    }
  };

  const toggleTheme = (): void => {
    updateThemePreference(resolvedTheme === "dark" ? "light" : "dark");
  };

  const popupNotification = notifications[0];
  const currentHour = new Date().getHours();
  const timeGreeting = currentHour < 12 ? "早上好" : currentHour < 18 ? "下午好" : "晚上好";
  const currentDate = new Intl.DateTimeFormat("zh-CN", {
    month: "long",
    day: "numeric",
    weekday: "long"
  }).format(new Date());
  const hasMessages = (conversation?.messages.length ?? 0) > 0
    || Boolean(pendingTurn && conversation && pendingTurn.conversationId === conversation.id);
  const openSettings = (tab: SettingsTab = "email"): void => {
    setActiveNav("settings");
    setSettingsTab(tab);
    setActiveView("settings");
  };
  const navigateTo = (
    section: "assistant" | "conversation" | "tasks" | "approvals" | "settings",
    panelId: string
  ): void => {
    setActiveNav(section);
    if (section === "settings") {
      setSettingsTab("email");
      setActiveView("settings");
      scrollToPanel(panelId);
      return;
    }
    setActiveView("workspace");
    if (section === "assistant" && conversationScrollRef.current) {
      const reducedMotion = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;
      conversationScrollRef.current.scrollTo({
        top: 0,
        behavior: scrollBehaviorForReducedMotion(reducedMotion)
      });
      return;
    }
    scrollToPanel(panelId);
  };
  const wakeLabel = status !== "connected"
    ? "连接后可使用语音"
    : wakeState === "error"
      ? "唤醒不可用，请重试"
      : wakeState === "awake"
        ? muted ? "麦克风已暂停" : "正在聆听"
        : "等待“贾维斯”唤醒";
  const toggleMicrophone = (): void => {
    const activeController = controller.current;
    if (!activeController) {
      void requestConnect();
      return;
    }
    if (muted && wakeState === "standby") {
      setError("请先说“贾维斯”唤醒本轮语音输入；文字输入始终可用。");
      return;
    }
    activeController.setMicrophoneMuted(!muted);
  };

  const phase9bAppState = backendConnectionState === "connected"
    ? "ready"
    : backendConnectionState === "connecting"
      ? "starting"
      : backendConnectionState;
  const phase9bRealtimeState = status === "degraded" ? "error" : status;
  const phase9bTaskStateValue = phase9bTaskState(tasks);
  const phase9bUserInputState = tasks.some(task => task.pendingUserInput) ? "pending" : "ready";
  const phase9bApprovalState = approvals[0]?.status ?? "ready";
  const delegateObservation = delegateWire && conversationCoordinator.current!.owns(
    delegateWire.selection, conversation?.id, shutdownStarted.current) ? delegateWire.observation : undefined;
  const phase9bDelegateTaskIpcState = conversation
    ? delegateTaskIpcState.conversationId === conversation.id
      && delegateTaskIpcState.bindingEpoch === conversationCoordinator.current!.capture(conversation.id).bindingEpoch
      ? delegateTaskIpcState
      : {
          startCount: 0,
          successCount: 0,
          errorCount: 0,
          lastErrorCategory: "none" as const
        }
    : {
        startCount: 0,
        successCount: 0,
        errorCount: 0,
        lastErrorCategory: "unavailable" as const
      };

  return (
    <ConfigProvider
      locale={zhCN}
      theme={{
        algorithm: resolvedTheme === "dark" ? theme.darkAlgorithm : theme.defaultAlgorithm,
        token: {
          colorPrimary: resolvedTheme === "dark" ? "#4F7CFF" : "#3B66F5",
          borderRadius: 10,
          fontFamily: '-apple-system, BlinkMacSystemFont, "SF Pro Text", "PingFang SC", "Hiragino Sans GB", "Microsoft YaHei UI", sans-serif'
        }
      }}
    >
      <main className="jarvis-shell" data-theme={resolvedTheme}>
        <div className="sr-only" aria-live="polite" aria-atomic="true">{actionAnnouncement}</div>
        <div className="sr-only" aria-hidden="true">
          <span data-testid="phase9b-app-status">{phase9bAppState}</span>
          <span data-testid="phase9b-realtime-status">{phase9bRealtimeState}</span>
          <span data-testid="phase9b-realtime-remote-track-count">{remoteTrackCount}</span>
          {conversation ? <span data-testid="phase9b-conversation-id">{conversation.id}</span> : null}
          <span data-testid="phase9b-message-count">{boundedPhase9bCount(conversation?.messageCount ?? 0)}</span>
          <span data-testid="phase9b-task-count">{boundedPhase9bCount(tasks.length)}</span>
          <span data-testid="phase9b-terminal-task-count">{boundedPhase9bCount(terminalTasks.length)}</span>
          <span data-testid="phase9b-terminal-task-id">{terminalTasks[0]?.taskId ?? ""}</span>
          <span data-testid="phase9b-terminal-task-status">{terminalTasks[0]?.status ?? ""}</span>
          <span data-testid="phase9b-artifact-count">{boundedPhase9bCount(artifacts.reduce((count, task) => count + task.artifacts.length, 0))}</span>
          <span data-testid="phase9b-artifact-restore-status">{artifactRestoreStatus}</span>
          <span data-testid="phase9b-notification-count">{boundedPhase9bCount(notifications.length)}</span>
          <span data-testid="phase9b-completed-notification-count">{boundedPhase9bCount(notifications.filter(item => item.type === "task.completed").length)}</span>
          <span data-testid="phase9b-approval-count">{boundedPhase9bCount(approvals.length)}</span>
          <span data-testid="phase9b-device-status">{phase9bDeviceState(device)}</span>
          <span data-testid="phase9b-codex-task-status">{phase9bTaskStateValue}</span>
          <span data-testid="phase9b-user-input-status">{phase9bUserInputState}</span>
          <span data-testid="phase9b-approval-status">{phase9bApprovalState}</span>
          <span data-testid="phase9b-signalr-status">{backendConnectionState}</span>
          <span data-testid="phase9b-delegate-tool-advertised">{delegateObservation?.delegateToolAdvertised ?? "unavailable"}</span>
          <span data-testid="phase9b-delegate-text-response-count">{delegateObservation?.delegateTextResponseCount ?? "unavailable"}</span>
          <span data-testid="phase9b-delegate-tool-response-count">{delegateObservation?.delegateToolResponseCount ?? "unavailable"}</span>
          <span data-testid="phase9b-delegate-sdk-call-count">{delegateObservation?.delegateSdkCallCount ?? "unavailable"}</span>
          <span data-testid="phase9b-delegate-ipc-start-count">{phase9bDelegateTaskIpcState.startCount}</span>
          <span data-testid="phase9b-delegate-ipc-success-count">{phase9bDelegateTaskIpcState.successCount}</span>
          <span data-testid="phase9b-delegate-ipc-error-count">{phase9bDelegateTaskIpcState.errorCount}</span>
          <span data-testid="phase9b-delegate-ipc-last-error-category">{phase9bDelegateTaskIpcState.lastErrorCategory}</span>
        </div>

        <aside className="side-rail" aria-label="主要导航">
          <div className="brand-mark" aria-label="Jarvis">J</div>
          <nav className="primary-nav" aria-label="主要导航">
            <button
              className={`nav-item ${activeNav === "assistant" ? "is-active" : ""}`}
              type="button"
              aria-current={activeNav === "assistant" ? "page" : undefined}
              aria-label="助手"
              onClick={() => navigateTo("assistant", "assistant-panel")}
            >
              <Icon name="assistant" size={18} />
              <span>中枢</span>
            </button>
            <button
              className={`nav-item ${activeNav === "conversation" ? "is-active" : ""}`}
              type="button"
              aria-current={activeNav === "conversation" ? "page" : undefined}
              aria-label="会话"
              onClick={() => navigateTo("conversation", "conversation-panel")}
            >
              <Icon name="conversation" size={18} />
              <span>记录</span>
            </button>
            <button
              className={`nav-item ${activeNav === "tasks" ? "is-active" : ""}`}
              type="button"
              aria-current={activeNav === "tasks" ? "page" : undefined}
              aria-label="任务"
              onClick={() => navigateTo("tasks", "task-panel")}
            >
              <Icon name="tasks" size={18} />
              <span>任务</span>
              {tasks.length > 0 ? <small>{tasks.length}</small> : null}
            </button>
            <button
              className={`nav-item ${activeNav === "approvals" ? "is-active" : ""}`}
              type="button"
              aria-current={activeNav === "approvals" ? "page" : undefined}
              aria-label="审批"
              onClick={() => navigateTo("approvals", "approval-panel")}
            >
              <Icon name="approvals" size={18} />
              <span>审批</span>
              {approvals.length > 0 ? <small className="is-alert">{approvals.length}</small> : null}
            </button>
            <button
              className={`nav-item ${activeNav === "settings" ? "is-active" : ""}`}
              type="button"
              aria-current={activeNav === "settings" ? "page" : undefined}
              aria-label="设置"
              onClick={() => navigateTo("settings", "system-panel")}
            >
              <Icon name="settings" size={18} />
              <span>设置</span>
            </button>
          </nav>

          <div className="side-footer">
            <button
              type="button"
              className="theme-toggle-btn"
              aria-label={resolvedTheme === "dark" ? "切换浅色主题" : "切换深色主题"}
              onClick={toggleTheme}
            >
              {resolvedTheme === "dark" ? <Sun size={17} /> : <Moon size={17} />}
            </button>
            <div className="avatar-badge" aria-hidden="true">
              <div className="avatar">H</div>
              <span className={`presence-dot is-${backendConnectionState}`} />
            </div>
          </div>
        </aside>

        <section className="workspace" id="assistant-panel">
          {activeView === "settings" ? (
            <SettingsView
              activeTab={settingsTab}
              onTabChange={tab => {
                setSettingsTab(tab);
                if (tab === "knowledge") {
                  void refreshKnowledge();
                }
              }}
              onClose={() => {
                setActiveView("workspace");
                setActiveNav("assistant");
              }}
              themePreference={themePreference}
              resolvedTheme={resolvedTheme}
              onThemePreferenceChange={updateThemePreference}
              shortcutStatus={shortcutStatus}
              shortcutBusy={shortcutBusy}
              shortcutNotice={shortcutNotice}
              onRefreshShortcuts={() => void refreshShortcuts()}
              onSaveShortcuts={input => saveShortcuts(input)}
              onOpenScreenRecordingSettings={() => void openScreenRecordingSettings()}
              emailAccounts={emailAccounts}
              emailBusyProvider={emailBusyProvider}
              emailNotice={emailNotice}
              emailMonitor={emailMonitor}
              monitorBusy={monitorBusy}
              monitorNotice={monitorNotice}
              vipInput={vipInput}
              keywordInput={keywordInput}
              onVipInputChange={setVipInput}
              onKeywordInputChange={setKeywordInput}
              onRefreshEmailAccounts={() => void refreshEmailAccounts()}
              onConnectEmailAccount={provider => void connectEmailAccount(provider)}
              onDisconnectEmailAccount={provider => void disconnectEmailAccount(provider)}
              onSaveEmailMonitorSettings={patch => void saveEmailMonitorSettings(patch)}
              onRunEmailMonitorNow={() => void runEmailMonitorNow()}
              mcpServers={mcpServers}
              mcpBusy={mcpBusy}
              mcpNotice={mcpNotice}
              mcpTestResults={mcpTestResults}
              onRefreshMcpServers={() => void refreshMcpServers()}
              onSaveMcpServer={input => saveMcpServer(input)}
              onDeleteMcpServer={serverId => void deleteMcpServer(serverId)}
              onTestMcpServer={serverId => void testMcpServer(serverId)}
              skills={skills}
              skillsBusy={skillsBusy}
              skillsNotice={skillsNotice}
              skillRunResults={skillRunResults}
              secrets={secrets}
              secretsBusy={secretsBusy}
              secretsNotice={secretsNotice}
              onRefreshSkills={() => void refreshSkills()}
              onSaveSkill={input => saveSkill(input)}
              onDeleteSkill={skillId => void deleteSkill(skillId)}
              onRunSkill={skillId => void runSkillNow(skillId)}
              onRefreshSecrets={() => void refreshSecrets()}
              onSaveSecret={input => saveSecret(input)}
              onDeleteSecret={name => void deleteSecret(name)}
              routines={routines}
              routinesBusy={routinesBusy}
              routinesNotice={routinesNotice}
              onRefreshRoutines={() => void refreshRoutines()}
              onSaveRoutine={input => saveRoutine(input)}
              onDeleteRoutine={routineId => void deleteRoutine(routineId)}
              onRunRoutineNow={routineId => void runRoutineNow(routineId)}
              memoryFacts={memoryFacts}
              memoryBusy={memoryBusy}
              memoryQuery={memoryQuery}
              onMemoryQueryChange={setMemoryQuery}
              onRefreshMemoryFacts={q => void refreshMemoryFacts(q)}
              onRetractMemoryFact={memoryId => void retractMemoryFact(memoryId)}
              knowledgeStatus={knowledgeStatus}
              knowledgeDocuments={knowledgeDocuments}
              knowledgeFolders={knowledgeFolders}
              knowledgeSearchHits={knowledgeSearchHits}
              knowledgeSearchMode={knowledgeSearchMode}
              knowledgeBusy={knowledgeBusy}
              knowledgeNotice={knowledgeNotice}
              onRefreshKnowledge={() => void refreshKnowledge()}
              onReindexKnowledge={() => void reindexKnowledge()}
              onSearchKnowledge={(query, sourceKind) => searchKnowledge(query, sourceKind)}
              onSaveKnowledgeNote={input => saveKnowledgeNote(input)}
              onUploadKnowledgeDocument={input => uploadKnowledgeDocument(input)}
              onDeleteKnowledgeDocument={documentId => void deleteKnowledgeDocument(documentId)}
              onSaveKnowledgeFolder={input => saveKnowledgeFolder(input)}
              onDeleteKnowledgeFolder={sourceId => void deleteKnowledgeFolder(sourceId)}
              onSyncKnowledgeFolder={sourceId => void syncKnowledgeFolder(sourceId)}
              onPickKnowledgeFolderPath={() => pickKnowledgeFolderPath()}
              projectProfiles={projectProfiles}
              projectProfilesBusy={projectProfilesBusy}
              projectProfilesNotice={projectProfilesNotice}
              onRefreshProjectProfiles={() => void refreshProjectProfiles()}
              onSaveProjectProfile={input => saveProjectProfile(input)}
              onDeleteProjectProfile={profileId => void deleteProjectProfile(profileId)}
              onApplyProjectProfile={applyProjectProfile}
              workspaceRoot={workspaceRoot}
              allowWriteFiles={allowWriteFiles}
              allowRunCommands={allowRunCommands}
              canSelectWorkspaceDirectory={typeof window.jarvis.selectWorkspaceDirectory === "function"}
              onSelectWorkspaceDirectory={() => void selectWorkspaceDirectory()}
              onClearWorkspaceDirectory={() => {
                setWorkspaceRoot(undefined);
                setAllowWriteFiles(false);
                setAllowRunCommands(false);
              }}
              onAllowWriteFilesChange={setAllowWriteFiles}
              onAllowRunCommandsChange={setAllowRunCommands}
              status={status}
              wakeState={wakeState}
              wakeLabel={wakeLabel}
              device={device}
              conversation={conversation ? {
                id: conversation.id,
                title: conversation.title,
                messageCount: conversation.messageCount
              } : undefined}
              recentConversations={recentConversations}
              onConnectVoice={() => void requestConnect()}
              onDisconnectVoice={() => void requestDisconnect()}
              voiceAutoScreen={voiceAutoScreen}
              onVoiceAutoScreenChange={next => {
                setVoiceAutoScreen(next);
                try {
                  localStorage.setItem("jarvis:voice-auto-screen", String(next));
                } catch {
                  // Ignore storage errors.
                }
              }}
              onCreateConversation={() => {
                setActiveView("workspace");
                setActiveNav("conversation");
                void createConversation();
              }}
              onSelectConversation={conversationId => {
                setConversationIdInput(conversationId);
                setActiveView("workspace");
                setActiveNav("conversation");
                void loadConversation(conversationId);
              }}
              backendConnectionState={backendConnectionState}
              diagnostics={diagnostics}
              diagnosticsActionState={getActionState("diagnostics-refresh")}
              onLoadDiagnostics={() => void loadDiagnostics()}
              mobilePairing={mobilePairing}
              creatingMobilePairing={creatingMobilePairing}
              mobilePairingActionState={mobilePairingActionState}
              onCreateMobilePairing={() => void createMobilePairing()}
              version={version}
            />
          ) : (
            <>
              <header className="workspace-hud">
                <div className="hud-identity">
                  <div className="hud-title-row">
                    <span className="hud-title">Jarvis</span>
                    <span className={`hud-live-status is-${backendConnectionState}`}>
                      <i aria-hidden="true" /> 常驻运行中
                    </span>
                  </div>
                  <div className="hud-meta-row">
                    <span className="workspace-context">{conversation?.title ?? "常驻中枢"}</span>
                    {device ? <span className="device-label">{desktopDeviceAudioLabel(device)}</span> : null}
                  </div>
                </div>

                <button
                  className={`voice-presence is-${status} is-${wakeState}`}
                  data-wake-state={wakeState}
                  type="button"
                  onClick={toggleMicrophone}
                  aria-label={status === "connected" ? wakeLabel : "连接 Realtime"}
                >
                  <span className="voice-orb"><Icon name="microphone" size={16} /></span>
                  <span className="waveform" aria-hidden="true">
                    {waveformHeights.map((height, index) => (
                      <span key={`${height}-${index}`} style={{ height }} />
                    ))}
                  </span>
                  <span className="voice-label" aria-live="polite">{wakeLabel}</span>
                </button>

                <div className="header-actions">
                  <button
                    className="icon-button notification-button"
                    type="button"
                    aria-label={`通知 ${notifications.length}`}
                    onClick={() => navigateTo("tasks", "notification-panel")}
                  >
                    <Icon name="bell" size={17} />
                    {notifications.length > 0 ? <span>{notifications.length}</span> : null}
                  </button>
                  <DesktopRealtimeRetryControls
                    status={status}
                    wakeState={wakeState}
                    hasController={Boolean(controller.current)}
                    persistenceRetryReason={persistenceRetryReason}
                    persistenceAction={getActionState("realtime-retry-persistence")}
                    wakeAction={getActionState("realtime-retry-wake")}
                    onRetryPersistence={() => void requestRetryPersistence()}
                    onRetryWake={() => void requestRetryWakeWord()}
                  />
                  <DesktopRealtimeConnectionControl
                    status={status}
                    connectAction={getActionState("realtime-connect")}
                    disconnectAction={getActionState("realtime-disconnect")}
                    onConnect={() => void requestConnect()}
                    onDisconnect={() => void requestDisconnect()}
                  />
                  <details className="session-menu">
                    <summary data-testid="phase9b-conversation-menu" aria-label="会话选项"><Icon name="chevron" size={17} /></summary>
                    <div className="session-popover">
                      <div className="session-popover-heading">
                        <strong>上下文</strong>
                        <button
                          type="button"
                          data-testid="phase9b-create-conversation"
                          onClick={() => void createConversation()}
                        >
                          <Icon name="new" size={16} /> 新建
                        </button>
                      </div>
                      <label htmlFor="conversation-id">加载已有上下文</label>
                      <div className="session-input-row">
                        <input
                          id="conversation-id"
                          data-testid="phase9b-conversation-input"
                          aria-label="Conversation ID"
                          value={conversationIdInput}
                          onChange={event => setConversationIdInput(event.target.value)}
                          placeholder="Conversation ID"
                        />
                        <button
                          type="button"
                          data-testid="phase9b-load-conversation"
                          onClick={() => void loadConversation()}
                        >加载</button>
                      </div>
                      {recentConversations.length > 0 ? (
                        <div className="recent-conversations">
                          <small>最近上下文</small>
                          <ul>
                            {recentConversations.slice(0, 8).map(item => (
                              <li key={item.id}>
                                <button
                                  type="button"
                                  className={conversation?.id === item.id ? "is-active" : ""}
                                  onClick={() => {
                                    setConversationIdInput(item.id);
                                    void loadConversation(item.id);
                                  }}
                                >
                                  <span>{item.title}</span>
                                  <small>{item.messageCount}</small>
                                </button>
                              </li>
                            ))}
                          </ul>
                        </div>
                      ) : null}
                      {conversation ? <small>{conversation.id}</small> : null}
                    </div>
                  </details>
                </div>
              </header>

              <div className="conversation-scroll" ref={conversationScrollRef}>
                {error ? (
                  <div className="error-banner" role="alert">
                    <span>{error}</span>
                    <button type="button" onClick={() => setError(undefined)} aria-label="关闭错误提示">
                      <Icon name="close" size={16} />
                    </button>
                  </div>
                ) : null}

                <section className="messages" id="conversation-panel" aria-label="Conversation messages">
                  {hasMessages ? (
                    <ol className="message-list">
                      {conversation?.messages.map((message, index) => {
                        const role = message.role.toLowerCase();
                        const fromAssistant = role === "assistant";
                        const timestampMs = fromAssistant
                          ? (message.completedAtMs ?? message.startedAtMs)
                          : (message.startedAtMs ?? message.completedAtMs);
                        const previousMessage = index > 0 ? conversation?.messages[index - 1] : undefined;
                        const duration = fromAssistant && previousMessage && previousMessage.role.toLowerCase() === "user"
                          ? formatTurnDuration(previousMessage.startedAtMs ?? previousMessage.completedAtMs, timestampMs)
                          : null;
                        const statusLower = message.status.toLowerCase();
                        const inFlight = fromAssistant && (statusLower === "pending" || statusLower === "streaming");
                        return (
                          <li
                            className={`is-${role} ${role === "user" ? "command-entry" : "briefing-card"}`}
                            key={message.id}
                          >
                            <MessageMeta
                              role={role}
                              timestampMs={timestampMs}
                              duration={duration ? `耗时 ${duration}` : undefined}
                              status={inFlight ? "处理中" : messageStatusLabel(message.status)}
                            />
                            {inFlight ? (
                              <p className="message-text">{message.voiceAcknowledgement || message.text || "正在思考…"}</p>
                            ) : fromAssistant ? (
                              <MarkdownMessage content={message.text ?? "（无文字内容）"} />
                            ) : (
                              <p className="message-text">{message.text ?? "（无文字内容）"}</p>
                            )}
                          </li>
                        );
                      })}
                      {pendingTurn && conversation && pendingTurn.conversationId === conversation.id ? (
                        <>
                          <li className="is-user command-entry is-pending" key={pendingTurn.userMessageId}>
                            <MessageMeta role="user" timestampMs={pendingTurn.sentAtMs} status="已派发" />
                            <p className="message-text">{pendingTurn.text}</p>
                          </li>
                          <li className="is-assistant briefing-card is-thinking" key={`${pendingTurn.userMessageId}-thinking`} aria-live="polite">
                            <MessageMeta
                              role="assistant"
                              timestampMs={pendingTurn.sentAtMs}
                              duration={`已耗时 ${formatElapsedSeconds(pendingTurn.sentAtMs, pendingNowMs)}`}
                              status="处理中…"
                            />
                            {replyStream?.conversationId === pendingTurn.conversationId && replyStream.text ? (
                              <MarkdownMessage content={replyStream.text} />
                            ) : (
                              <div className="message-thinking">
                                <span className="thinking-dots" aria-hidden="true">
                                  <span />
                                  <span />
                                  <span />
                                </span>
                                <span>Jarvis 正在分析上下文并调用工具…</span>
                              </div>
                            )}
                          </li>
                        </>
                      ) : null}
                    </ol>
                  ) : (
                    <div className="empty-conversation">
                      <p className="date-line">{timeGreeting}，Hobo · {currentDate}</p>
                      <h1 id="assistant-heading">常驻工作台已就绪，请下达指令</h1>
                      <Prompts
                        className="command-prompts"
                        items={[
                          {
                            key: "triage-email",
                            icon: <Mail size={16} />,
                            label: "整理今日未读邮件",
                            description: "聚焦最紧急与较重要事项，自动过滤广告推广"
                          },
                          {
                            key: "check-email",
                            icon: <ShieldCheck size={16} />,
                            label: "检查邮箱接入状态",
                            description: "核对 OAuth 授权与定时巡检运行情况"
                          },
                          {
                            key: "workspace-task",
                            icon: <FolderOpen size={16} />,
                            label: "总结当前工作区待办",
                            description: "扫描项目进展并提取下一步行动项"
                          }
                        ]}
                        onItemClick={info => {
                          if (info.data.key === "triage-email") {
                            void sendTyped(UNREAD_EMAIL_TRIAGE_PROMPT);
                          } else if (info.data.key === "check-email") {
                            setDraft("检查当前 Outlook 和 Gmail 邮箱连接状态");
                          } else {
                            setDraft("总结当前工作区的待办事项和最近进展");
                          }
                        }}
                      />
                      <div className="empty-actions">
                        <Button type="primary" className="empty-primary" icon={<Plus size={16} />} onClick={() => void createConversation()}>
                          创建上下文
                        </Button>
                      </div>
                    </div>
                  )}
                </section>
              </div>

              <footer className="composer-wrap">
                {screenPermissionDenied ? (
                  <div className="capture-permission-banner" role="alert">
                    <span>需要屏幕录制权限才能截取屏幕或应用窗口。</span>
                    <div style={{ display: "flex", gap: 8 }}>
                      <Button size="small" type="primary" onClick={() => void openScreenRecordingSettings()}>
                        打开系统设置
                      </Button>
                      <Button size="small" onClick={() => setScreenPermissionDenied(false)}>
                        关闭
                      </Button>
                    </div>
                  </div>
                ) : null}
                <div
                  className={`composer-dock ${dragOverComposer ? "is-drag-over" : ""}`}
                  onDragOver={event => {
                    if (event.dataTransfer?.types.includes("Files")) {
                      event.preventDefault();
                      setDragOverComposer(true);
                    }
                  }}
                  onDragLeave={() => setDragOverComposer(false)}
                  onDrop={event => {
                    event.preventDefault();
                    setDragOverComposer(false);
                    const files = Array.from(event.dataTransfer?.files ?? []).slice(0, 4);
                    for (const file of files) {
                      void uploadAttachmentFile(file);
                    }
                  }}
                >
                  {pendingAttachments.length > 0 ? (
                    <div className="pending-attachments-row">
                      {pendingAttachments.map(att => (
                        <span key={att.id} className="pending-attachment-chip">
                          {att.isImage && att.previewDataUrl ? (
                            <img
                              src={att.previewDataUrl}
                              alt={att.fileName}
                              className="pending-attachment-thumb"
                            />
                          ) : (
                            <span>{att.isImage ? "🖼️" : "📄"}</span>
                          )}
                          <span className="pending-attachment-name">{att.fileName}</span>
                          <button
                            type="button"
                            aria-label={`移除附件 ${att.fileName}`}
                            className="pending-attachment-remove"
                            onClick={() => void removePendingAttachment(att.id)}
                          >
                            ×
                          </button>
                        </span>
                      ))}
                    </div>
                  ) : null}
                  <form className="composer" onSubmit={event => { event.preventDefault(); void sendTyped(); }}>
                    <input
                      ref={attachmentFileInputRef}
                      type="file"
                      style={{ display: "none" }}
                      accept="image/*,.pdf,.txt,.md,.json,.csv,.xml,.ts,.tsx,.js,.cs,.py,.yaml,.yml,.log"
                      onChange={event => {
                        const file = event.target.files?.[0];
                        event.target.value = "";
                        if (file) {
                          void uploadAttachmentFile(file);
                        }
                      }}
                    />
                    <input
                      ref={composerInputRef}
                      aria-label="Typed message"
                      data-testid="phase9b-fixture-input"
                      value={draft}
                      onChange={event => setDraft(event.target.value)}
                      onPaste={event => void handleComposerPaste(event)}
                      placeholder="直接下达指令、拖拽或粘贴截图（⌘⇧A 截屏）…"
                    />
                    <button
                      className={`composer-mic ${!muted ? "is-listening" : ""}`}
                      type="button"
                      onClick={toggleMicrophone}
                      disabled={status !== "connected"}
                      aria-label={muted ? "唤醒麦克风" : "关闭麦克风"}
                    >
                      <Icon name="microphone" size={18} />
                    </button>
                    <button
                      className="composer-send"
                      data-testid="phase9b-send-fixture"
                      type="submit"
                      disabled={!canSendTextMessage(
                        Boolean(conversation),
                        status,
                        connectGate.current?.isRunning ?? false,
                        textTurnInFlight,
                        typeof window.jarvis.sendTextTurn === "function"
                      ) || (!draft.trim() && pendingAttachments.length === 0)}
                      aria-label="发送文字"
                    >
                      <Icon name="send" size={17} />
                    </button>
                  </form>
                  <div className="agent-toolbar">
                    <div className="agent-toolbar-group">
                      <span className={`agent-mode-indicator ${textTurnInFlight ? "is-busy" : status === "connected" ? "is-voice" : "is-text"}`}>
                        <i aria-hidden="true" />
                        {textTurnInFlight
                          ? "Agent 处理中…"
                          : status === "connected"
                            ? "语音 + 文本在线"
                            : "纯文本 Agent 就绪"}
                      </span>
                      <button
                        type="button"
                        className="toolbar-action"
                        onClick={() => void sendTyped(UNREAD_EMAIL_TRIAGE_PROMPT)}
                        disabled={!canSendTextMessage(
                          true,
                          status,
                          connectGate.current?.isRunning ?? false,
                          textTurnInFlight,
                          typeof window.jarvis.sendTextTurn === "function"
                        )}
                      >
                        整理未读邮件
                      </button>
                      <button
                        type="button"
                        className="toolbar-action"
                        onClick={() => setDraft("检查当前 Outlook 和 Gmail 邮箱连接状态")}
                      >
                        检查邮箱连接
                      </button>
                    </div>
                    <div className="agent-toolbar-group">
                      <button
                        type="button"
                        className="toolbar-action"
                        disabled={captureBusy || attachmentUploading}
                        onClick={() => void captureScreenNow()}
                      >
                        {captureBusy ? "截屏中…" : "截屏"}
                      </button>
                      <button
                        type="button"
                        className="toolbar-action"
                        disabled={captureBusy || attachmentUploading}
                        onClick={() => void openCaptureSourcePicker()}
                      >
                        选窗口
                      </button>
                      <button
                        type="button"
                        className="toolbar-action"
                        disabled={attachmentUploading}
                        onClick={() => attachmentFileInputRef.current?.click()}
                      >
                        {attachmentUploading ? "上传中…" : "添加附件"}
                      </button>
                      <button
                        type="button"
                        className="toolbar-action"
                        onClick={() => void pasteClipboardContext()}
                      >
                        贴入剪贴板
                      </button>
                      <button
                        type="button"
                        className="toolbar-action"
                        onClick={() => openSettings(workspaceRoot ? "workspace" : "email")}
                      >
                        {workspaceRoot ? `目录：${workspaceLabel(workspaceRoot)}` : "偏好设置"}
                      </button>
                    </div>
                  </div>
                </div>
                <Modal
                  open={capturePickerOpen}
                  title="选择要截取的屏幕或应用窗口"
                  footer={null}
                  width={680}
                  onCancel={() => setCapturePickerOpen(false)}
                >
                  {captureSources.length > 0 ? (
                    <div className="capture-picker-grid">
                      {captureSources.map(source => (
                        <button
                          key={source.id}
                          type="button"
                          className="capture-source-card"
                          onClick={() => void captureScreenNow(source.id)}
                        >
                          <img src={source.thumbnailDataUrl} alt={source.name} className="capture-source-thumb" />
                          <span className="capture-source-label">
                            {source.kind === "screen" ? "屏幕" : "窗口"} · {source.name}
                          </span>
                        </button>
                      ))}
                    </div>
                  ) : (
                    <p style={{ margin: 0, color: "var(--text-soft)" }}>暂无可截取的屏幕或窗口。</p>
                  )}
                </Modal>
                <div className="composer-note">
                  <span>纯文本直接执行已就绪，输入 /task 任务描述 可直派后台任务</span>
                  <button type="button" onClick={() => controller.current?.interrupt()} disabled={status !== "connected"}>
                    停止回答
                  </button>
                </div>
              </footer>
            </>
          )}
        </section>

      <aside className="action-center" aria-label="行动中心">
        <header className="action-header">
          <h2>行动中心</h2>
          <div className="action-header-meta">
            <span className={`control-status is-${backendConnectionState}`}>
              <i aria-hidden="true" /> {backendConnectionState === "connected" ? "已连接" : backendConnectionState}
            </span>
            <button type="button" className="toolbar-action" onClick={() => openSettings("email")}>
              设置
            </button>
          </div>
        </header>

        <div className="action-scroll">
          <section className="action-section approvals-section" id="approval-panel" aria-label="Approval Requests">
            <div className="action-section-title">
              <h3>待审批</h3>
              <span className={(approvals.length + externalActions.length) > 0 ? "is-alert" : ""}>{approvals.length + externalActions.length}</span>
            </div>
            {(approvals.length > 0 || externalActions.length > 0) ? (
              <div className="approval-list">
                {approvals.map((approval, approvalIndex) => {
                  const approveState = getActionState(`approval-approve:${approval.id}`);
                  const denyState = getActionState(`approval-deny:${approval.id}`);
                  const approvalBusy = resolvingApprovalIds.has(approval.id);
                  const approvalActionUnavailable = actionUnavailable(approveState)
                    || actionUnavailable(denyState);
                  return (
                    <article className="approval-item" key={approval.id}>
                      <div className="approval-heading">
                        <span><Icon name="approvals" size={18} /></span>
                        <div>
                          <strong>{approvalKindLabel(approval.kind)}</strong>
                          <small>需要你的明确决定</small>
                        </div>
                      </div>
                      <p>{approval.reason}</p>
                      <small className="approval-context">Task {approval.taskId} · Device {approval.deviceId}</small>
                      <div className="approval-actions">
                        <button
                          className="approve-button"
                          type="button"
                          {...(approvalIndex === 0 ? { "data-testid": "phase9b-approve" } : {})}
                          disabled={approvalBusy || approvalActionUnavailable}
                          aria-busy={approveState?.status === "pending"}
                          onClick={() => void resolveApproval(approval.id, "approve")}
                        >
                          {actionButtonLabel(approveState, "仅批准本次", "重试批准")}
                        </button>
                        <button
                          type="button"
                          {...(approvalIndex === 0 ? { "data-testid": "phase9b-deny" } : {})}
                          disabled={approvalBusy || approvalActionUnavailable}
                          aria-busy={denyState?.status === "pending"}
                          onClick={() => void resolveApproval(approval.id, "deny")}
                        >
                          {actionButtonLabel(denyState, "拒绝", "重试拒绝")}
                        </button>
                      </div>
                      <ActionFeedback state={approveState ?? denyState} />
                    </article>
                  );
                })}
                {externalActions.map(action => {
                  const busy = busyExternalActionIds.has(action.id);
                  const expanded = expandedExternalActionIds.has(action.id);
                  const preview = formatExternalActionPreview(action.payloadJson);
                  return (
                    <article className="approval-item" key={`ext-${action.id}`}>
                      <div className="approval-heading">
                        <span><Icon name="approvals" size={18} /></span>
                        <div>
                          <strong>{action.actionKind}</strong>
                          <small>{action.provider.toUpperCase()} · 待确认外部写入</small>
                        </div>
                      </div>
                      <p>{action.summary}</p>
                      {preview ? (
                        <div style={{ marginBottom: 8 }}>
                          <button
                            type="button"
                            className="toolbar-action"
                            onClick={() => {
                              setExpandedExternalActionIds(prev => {
                                const next = new Set(prev);
                                if (next.has(action.id)) {
                                  next.delete(action.id);
                                } else {
                                  next.add(action.id);
                                }
                                return next;
                              });
                            }}
                          >
                            {expanded ? "收起详情" : "查看详情/代码"}
                          </button>
                          {expanded ? (
                            <pre style={{ marginTop: 6, marginBottom: 0, padding: 8, borderRadius: 6, fontSize: 11, maxHeight: 180, overflow: "auto", background: "rgba(128,128,128,0.12)" }}>
                              {preview}
                            </pre>
                          ) : null}
                        </div>
                      ) : null}
                      <div className="approval-actions">
                        <button
                          className="approve-button"
                          type="button"
                          disabled={busy}
                          onClick={() => void decideExternalAction(action.id, "approve", false)}
                        >
                          {busy ? "执行中…" : "批准执行"}
                        </button>
                        {action.actionKind === "skill.run" ? (
                          <button
                            type="button"
                            disabled={busy}
                            onClick={() => void decideExternalAction(action.id, "approve", true)}
                          >
                            批准并信任
                          </button>
                        ) : null}
                        <button
                          type="button"
                          disabled={busy}
                          onClick={() => void decideExternalAction(action.id, "reject")}
                        >
                          拒绝
                        </button>
                      </div>
                    </article>
                  );
                })}
              </div>
            ) : <p className="empty-state">当前没有待审批操作</p>}
          </section>

          <section className="action-section" id="task-panel" aria-label="Task Center">
            <div className="action-section-title">
              <h3>进行中的任务</h3>
              <span>{tasks.length}</span>
            </div>
            {tasks.length > 0 ? (
              <div className="task-list">
                {tasks.map(task => (
                  <article className={`task-item is-${task.status}`} key={task.id}>
                    <div className="task-heading">
                      <span className="task-icon"><Icon name="tasks" size={16} /></span>
                      <div>
                        <strong>{task.goal ?? task.id}</strong>
                        <small>{taskStatusLabel(task.status)}</small>
                      </div>
                      <Icon name="chevron" size={15} />
                    </div>
                    {task.status === "running" ? <div className="activity-line" aria-hidden="true"><span /></div> : null}
                    {task.progressSummary || task.resultSummary ? (
                      <p className="task-summary">{task.progressSummary ?? task.resultSummary}</p>
                    ) : null}
                    {task.pendingUserInput ? (
                      <TaskUserInputForm
                        task={task}
                        onSubmitted={() => refreshFeed(conversation?.id)}
                        onReconcile={() => reconcileTaskInput(task.id, task.pendingUserInput!.requestId)}
                        onError={reason => setError(desktopActionMessage(reason))}
                        runAction={runAction}
                        getActionState={getActionState}
                      />
                    ) : null}
                    {task.status !== "succeeded" && task.status !== "failed" && task.status !== "cancelled" ? (
                      <button
                        data-testid="phase9b-cancel-task"
                        className="text-action"
                        type="button"
                        disabled={actionUnavailable(getActionState(`task-cancel:${task.id}`))}
                        aria-busy={getActionState(`task-cancel:${task.id}`)?.status === "pending"}
                        onClick={() => void cancelTask(task.id)}
                      >
                        {actionButtonLabel(getActionState(`task-cancel:${task.id}`), "取消任务", "重试取消")}
                      </button>
                    ) : null}
                    <ActionFeedback state={getActionState(`task-cancel:${task.id}`)} />
                  </article>
                ))}
              </div>
            ) : <p className="empty-state">没有正在执行的任务</p>}
          </section>

          <section className="action-section" id="notification-panel" aria-label="Notifications">
            <div className="action-section-title">
              <h3>通知</h3>
              <span>{notifications.length}</span>
            </div>
            {notifications.length > 0 ? (
              <div className="notification-list">
                {notifications.map(notification => (
                  <article className="notification-item" key={notification.id}>
                    <strong>{notification.title}</strong>
                    <p>{notification.body}</p>
                    <div className="notification-actions">
                      {notification.type === "email.important" ? (
                        <button
                          type="button"
                          onClick={() => {
                            setDraft(`请帮我详细查看并整理这封重要邮件，给出处理建议：\n${notification.title}\n${notification.body}`);
                          }}
                        >
                          让 Jarvis 详情整理
                        </button>
                      ) : null}
                      {notification.actions?.includes("acknowledge") ? (
                        <button
                          type="button"
                          disabled={actionUnavailable(getActionState(`notification-acknowledge:${notification.id}`))}
                          aria-busy={getActionState(`notification-acknowledge:${notification.id}`)?.status === "pending"}
                          onClick={() => void acknowledgeNotification(notification.id)}
                        >
                          {actionButtonLabel(getActionState(`notification-acknowledge:${notification.id}`), "确认处理", "重试确认")}
                        </button>
                      ) : null}
                      <button
                        type="button"
                        disabled={actionUnavailable(getActionState(`notification-read:${notification.id}`))}
                        aria-busy={getActionState(`notification-read:${notification.id}`)?.status === "pending"}
                        onClick={() => void readNotification(notification.id)}
                      >
                        {actionButtonLabel(getActionState(`notification-read:${notification.id}`), "已读", "重试已读")}
                      </button>
                      <button
                        type="button"
                        disabled={actionUnavailable(getActionState(`notification-dismiss:${notification.id}`))}
                        aria-busy={getActionState(`notification-dismiss:${notification.id}`)?.status === "pending"}
                        onClick={() => void dismissNotification(notification.id)}
                      >
                        {actionButtonLabel(getActionState(`notification-dismiss:${notification.id}`), "忽略", "重试忽略")}
                      </button>
                    </div>
                    <NotificationActionFeedback states={{
                      delivered: getActionState(notificationDeliveredActionKey(notification.id)),
                      acknowledge: getActionState(`notification-acknowledge:${notification.id}`),
                      read: getActionState(`notification-read:${notification.id}`),
                      dismiss: getActionState(`notification-dismiss:${notification.id}`)
                    }} />
                  </article>
                ))}
              </div>
            ) : <p className="empty-state">没有未读通知</p>}
          </section>

          {terminalTasks.length > 0 ? (
            <section className="action-section terminal-task-section" aria-label="Completed Tasks" data-testid="phase9b-terminal-task-section">
              <div className="action-section-title">
                <h3>已结束的任务</h3>
                <span data-testid="phase9b-terminal-task-count">{boundedPhase9bCount(terminalTasks.length)}</span>
              </div>
              <div className="terminal-task-list" data-testid="phase9b-terminal-task-list">
                {terminalTasks.map(task => (
                  <article className={`terminal-task-item is-${task.status}`} key={task.taskId} data-testid="phase9b-terminal-task">
                    <div className="task-heading">
                      <span className="task-icon"><Icon name="tasks" size={16} /></span>
                      <div>
                        {task.goal ? <p className="terminal-task-goal">{task.goal}</p> : null}
                        <strong data-testid="phase9b-terminal-task-id">{task.taskId}</strong>
                        <small data-testid="phase9b-terminal-task-status">{task.status}</small>
                      </div>
                    </div>
                    {task.resultSummary ? (
                      <p className="task-summary">{task.resultSummary}</p>
                    ) : task.errorMessage ? (
                      <p className="task-summary">{task.errorMessage}</p>
                    ) : null}
                  </article>
                ))}
              </div>
            </section>
          ) : null}

          {artifacts.length > 0 || artifactRestoreStatus === "partial" ? (
            <section className="action-section artifact-section" aria-label="Task Artifacts" data-testid="phase9b-artifact-section">
              <div className="action-section-title">
                <h3>任务产物</h3>
                <span>{boundedPhase9bCount(artifacts.reduce((count, task) => count + task.artifacts.length, 0))}</span>
              </div>
              {artifactRestoreStatus === "partial" ? (
                <p className="artifact-restore-note" data-testid="phase9b-artifact-restore-notice">恢复尚不完整，请稍后重试。</p>
              ) : null}
              <div className="artifact-list">
                {artifacts.map(task => (
                  <article className="artifact-task" key={task.taskId} data-testid="phase9b-artifact-task">
                    <div className="task-heading">
                      <span className="task-icon"><Icon name="tasks" size={16} /></span>
                      <div>
                        <strong>{task.taskId}</strong>
                        <small>{task.status}</small>
                      </div>
                    </div>
                    <ul className="artifact-manifest">
                      {task.artifacts.map(artifact => (
                        <li key={`${artifact.sha256}:${artifact.size}:${artifact.contentType}`}>
                          <span data-testid="phase9b-artifact-sha256">{artifact.sha256}</span>
                          <small><span data-testid="phase9b-artifact-size">{artifact.size}</span> bytes · <span data-testid="phase9b-artifact-content-type">{artifact.contentType}</span></small>
                        </li>
                      ))}
                    </ul>
                  </article>
                ))}
              </div>
            </section>
          ) : null}

          <section className="action-section system-section" id="system-panel" aria-label="系统状态">
            <div className="action-section-title">
              <h3>系统</h3>
              <button
                className="diagnostics-button"
                type="button"
                onClick={() => void loadDiagnostics()}
                disabled={getActionState("diagnostics-refresh")?.status === "pending"
                  || getActionState("diagnostics-refresh")?.status === "terminal"}
                aria-busy={getActionState("diagnostics-refresh")?.status === "pending"}
              >
                <Icon name="diagnostics" size={15} />
                {actionButtonLabel(getActionState("diagnostics-refresh"), "运行诊断", "重试诊断")}
              </button>
            </div>
            <div className="system-list">
              <div><span><i className={`is-${backendConnectionState}`} />Backend</span><small>{backendConnectionState}</small></div>
              <div><span><i className={`is-${status}`} />Realtime</span><small>{realtimeStatusLabel(status)}</small></div>
              <div><span><i className={wakeState === "awake" ? "is-connected" : ""} />麦克风</span><small>{wakeLabel}</small></div>
              <div><span><i className={`is-${device?.status ?? "disconnected"}`} />Desktop 设备</span><small>{device ? desktopDeviceStatusLabel(device) : "未加载"}</small></div>
            </div>
            {diagnostics ? (
              <div className="diagnostics-panel" aria-label="运行诊断">
                <div><span>Backend</span><strong>{diagnostics.version}</strong></div>
                <div><span>Database</span><strong>{diagnostics.databaseAvailable ? "正常" : "不可用"}</strong></div>
                <div><span>Uptime</span><strong>{diagnostics.uptimeSeconds}s</strong></div>
                <div><span>Outbox</span><strong>{diagnostics.pendingOutbox}</strong></div>
                <div><span>Devices</span><strong>{diagnostics.onlineDevices}</strong></div>
                <p>Workers {Object.entries(diagnostics.workers).map(([name, state]) => `${name}:${state}`).join(" · ") || "none"}</p>
                <p>Circuits {Object.entries(diagnostics.circuits).map(([name, state]) => `${name}:${state}`).join(" · ") || "none"}</p>
              </div>
            ) : null}
          </section>

          <section className="action-section pairing-section" aria-label="Mobile Pairing">
            <div className="action-section-title">
              <h3>移动端配对</h3>
              <Icon name="link" size={16} />
            </div>
            <p>生成一次性配对码，连接你的手机。</p>
            <button
              type="button"
              onClick={() => void createMobilePairing()}
              disabled={creatingMobilePairing
                || mobilePairingActionState?.status === "pending"
                || mobilePairingActionState?.status === "terminal"}
              aria-busy={creatingMobilePairing}
            >
              {creatingMobilePairing
                ? "生成中…"
                : actionButtonLabel(mobilePairingActionState, "生成配对码", "重试配对")}
            </button>
            <ActionFeedback state={mobilePairingActionState} />
            {mobilePairing ? (
              <div className="pairing-code">
                <code>{mobilePairing.code}</code>
                <small>{new Date(mobilePairing.expiresAtMs).toLocaleTimeString()} 前有效</small>
              </div>
            ) : null}
          </section>
        </div>
        <footer className="version-line">Desktop {version}</footer>
      </aside>

      {popupNotification ? (
        <aside className="notification-toast" role="dialog" aria-label="Notification popup" aria-live="polite">
          <div>
            <h2>{popupNotification.title}</h2>
            <p>{popupNotification.body}</p>
          </div>
          <div className="toast-actions">
            {popupNotification.actions?.includes("acknowledge") ? (
              <button
                type="button"
                disabled={actionUnavailable(getActionState(`notification-acknowledge:${popupNotification.id}`))}
                aria-busy={getActionState(`notification-acknowledge:${popupNotification.id}`)?.status === "pending"}
                onClick={() => void acknowledgeNotification(popupNotification.id)}
              >
                {actionButtonLabel(getActionState(`notification-acknowledge:${popupNotification.id}`), "确认已处理", "重试确认")}
              </button>
            ) : null}
            <button
              type="button"
              disabled={actionUnavailable(getActionState(`notification-read:${popupNotification.id}`))}
              aria-busy={getActionState(`notification-read:${popupNotification.id}`)?.status === "pending"}
              onClick={() => void readNotification(popupNotification.id)}
            >
              {actionButtonLabel(getActionState(`notification-read:${popupNotification.id}`), "已读并关闭", "重试已读")}
            </button>
            <button
              type="button"
              disabled={actionUnavailable(getActionState(`notification-dismiss:${popupNotification.id}`))}
              aria-busy={getActionState(`notification-dismiss:${popupNotification.id}`)?.status === "pending"}
              onClick={() => void dismissNotification(popupNotification.id)}
            >
              {actionButtonLabel(getActionState(`notification-dismiss:${popupNotification.id}`), "忽略", "重试忽略")}
            </button>
            <NotificationActionFeedback states={{
              delivered: getActionState(notificationDeliveredActionKey(popupNotification.id)),
              acknowledge: getActionState(`notification-acknowledge:${popupNotification.id}`),
              read: getActionState(`notification-read:${popupNotification.id}`),
              dismiss: getActionState(`notification-dismiss:${popupNotification.id}`)
            }} />
          </div>
        </aside>
      ) : null}
      </main>
    </ConfigProvider>
  );
}
