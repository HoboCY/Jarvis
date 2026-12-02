import { useEffect, useRef, useState, type ReactNode } from "react";
import { decodeSignalREventEnvelope } from "@jarvis/contracts-ts";
import "./app.css";
import { MarkdownMessage } from "./MarkdownMessage.js";
import {
  ConversationSelectionOperationCoordinator,
  restoreSelectedConversation,
  type ConversationSelectionSnapshot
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
  inputModality?: string | null;
  outputModality?: string | null;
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
  vipSenders: string[];
  importantKeywords: string[];
  lastCheckedAtMs: number | null;
  lastSummary: string | null;
  lastError: string | null;
  connectedAccountCount: number;
};

function parseRuleTextList(value: string): string[] {
  return value
    .split(/[,，\n]/)
    .map(item => item.trim())
    .filter(item => item.length > 0);
}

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

const waveformHeights = [3, 5, 8, 4, 12, 7, 18, 8, 5, 13, 22, 9, 5, 15, 8, 4, 10, 17, 7, 5, 11, 6, 3];

function Icon({ name, size = 20 }: { name: IconName; size?: number }) {
  const paths: Record<IconName, ReactNode> = {
    approvals: <><path d="M12 3 4.5 6v5.2c0 4.6 3.1 8.8 7.5 9.8 4.4-1 7.5-5.2 7.5-9.8V6L12 3Z" /><path d="m8.8 12 2.1 2.1 4.4-4.5" /></>,
    assistant: <><circle cx="12" cy="12" r="8.5" /><circle cx="12" cy="12" r="3.5" /><path d="M12 1.5v2M12 20.5v2M1.5 12h2M20.5 12h2" /></>,
    bell: <><path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9" /><path d="M10 21h4" /></>,
    chevron: <path d="m9 18 6-6-6-6" />,
    close: <><path d="m6 6 12 12M18 6 6 18" /></>,
    conversation: <><path d="M21 13a7 7 0 0 1-7 7H7l-4 2 1.3-4A8.8 8.8 0 0 1 3 13a9 9 0 0 1 18 0Z" /><path d="M8 12h.01M12 12h.01M16 12h.01" /></>,
    diagnostics: <><path d="M3 12h4l2-6 4 12 2-6h6" /><path d="M4 4h16v16H4z" /></>,
    link: <><path d="M10 13a5 5 0 0 0 7.5.5l2-2a5 5 0 0 0-7-7l-1.2 1.2" /><path d="M14 11a5 5 0 0 0-7.5-.5l-2 2a5 5 0 0 0 7 7l1.2-1.2" /></>,
    microphone: <><rect x="9" y="3" width="6" height="12" rx="3" /><path d="M5 11a7 7 0 0 0 14 0M12 18v3M9 21h6" /></>,
    new: <><path d="M12 5v14M5 12h14" /><circle cx="12" cy="12" r="9" /></>,
    send: <><path d="m22 2-7 20-4-9-9-4 20-7Z" /><path d="M22 2 11 13" /></>,
    settings: <><circle cx="12" cy="12" r="3" /><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.9l.1.1-2.8 2.8-.1-.1a1.7 1.7 0 0 0-1.9-.3 1.7 1.7 0 0 0-1 1.6v.2h-4V21a1.7 1.7 0 0 0-1-1.6 1.7 1.7 0 0 0-1.9.3l-.1.1L4.2 17l.1-.1a1.7 1.7 0 0 0 .3-1.9A1.7 1.7 0 0 0 3 14H2.8v-4H3a1.7 1.7 0 0 0 1.6-1 1.7 1.7 0 0 0-.3-1.9L4.2 7 7 4.2l.1.1A1.7 1.7 0 0 0 9 4.6 1.7 1.7 0 0 0 10 3V2.8h4V3a1.7 1.7 0 0 0 1 1.6 1.7 1.7 0 0 0 1.9-.3l.1-.1L19.8 7l-.1.1a1.7 1.7 0 0 0-.3 1.9 1.7 1.7 0 0 0 1.6 1h.2v4H21a1.7 1.7 0 0 0-1.6 1Z" /></>,
    tasks: <><rect x="4" y="3" width="16" height="18" rx="2" /><path d="M8 8h8M8 12h8M8 16h5" /></>
  };

  return (
    <svg
      aria-hidden="true"
      className="icon"
      fill="none"
      height={size}
      viewBox="0 0 24 24"
      width={size}
    >
      <g stroke="currentColor" strokeLinecap="round" strokeLinejoin="round" strokeWidth="1.6">
        {paths[name]}
      </g>
    </svg>
  );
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
                  <option key={option.label} value={option.label}>{option.label} — {option.description}</option>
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
    inputModality: typeof item.inputModality === "string" ? item.inputModality : null,
    outputModality: typeof item.outputModality === "string" ? item.outputModality : null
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

export function App() {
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
  const [pendingTurn, setPendingTurn] = useState<{ conversationId: string; userMessageId: string; text: string } | undefined>();
  const [workspaceRoot, setWorkspaceRoot] = useState<string | undefined>();
  const [allowWriteFiles, setAllowWriteFiles] = useState(false);
  const [allowRunCommands, setAllowRunCommands] = useState(false);
  const [recentConversations, setRecentConversations] = useState<readonly ConversationSummaryItem[]>([]);
  const [emailAccounts, setEmailAccounts] = useState<readonly DesktopEmailAccount[]>([]);
  const [emailBusyProvider, setEmailBusyProvider] = useState<"outlook" | "gmail" | undefined>();
  const [emailNotice, setEmailNotice] = useState<string | undefined>();
  const [emailMonitor, setEmailMonitor] = useState<DesktopEmailMonitorSettings | undefined>();
  const [monitorBusy, setMonitorBusy] = useState(false);
  const [monitorNotice, setMonitorNotice] = useState<string | undefined>();
  const [vipInput, setVipInput] = useState("");
  const [keywordInput, setKeywordInput] = useState("");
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

  async function createConversationFor(generation: number): Promise<Conversation | undefined> {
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
          const value = await window.jarvis.getConversation(conversationId);
          if (!isCurrentConversationOperation(generation)) {
            throw new Error("Conversation operation is stale.");
          }
          return conversationFrom(value);
        },
        clear: async () => {
          const cleared = await conversationCoordinator.current!.clear(
            generation,
            () => window.jarvis.clearConversationSelection());
          if (!cleared) {
            throw new Error("Conversation operation is stale.");
          }
        },
        create: () => createConversationFor(generation),
        isNotFound: isConversationNotFound
      });
      if (!isCurrentConversationOperation(generation)) {
        return false;
      }
      if (result.status === "retryable") {
        startupSelectionRetry.current = result.conversationId;
        setError("会话暂时不可用，请稍后重试。");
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
      nextController.setWakeAcknowledgementPlayer(createBrowserWakeAcknowledgementPlayer());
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

  useEffect(() => {
    void refreshEmailAccounts();
    void refreshEmailMonitor();
    const handleFocus = (): void => {
      void refreshEmailAccounts();
      void refreshEmailMonitor();
    };
    window.addEventListener("focus", handleFocus);
    return () => window.removeEventListener("focus", handleFocus);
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

  async function sendTyped(): Promise<void> {
    const text = draft.trim();
    const activeConversation = conversationRef.current ?? conversation;
    if (!text || !activeConversation || textTurnInFlight) {
      return;
    }

    const activeController = controller.current;
    const conversationSelection = conversationCoordinator.current!.capture(activeConversation.id);
    const ownsActiveConversation = (): boolean => conversationCoordinator.current!.owns(
      conversationSelection,
      conversationRef.current?.id,
      shutdownStarted.current);

    // Route normal typed messages directly to the backend MAF Agent Harness (with email/task/memory tools).
    // Preserve the Realtime typed-fixture path only when Phase 9B live voice observation is explicitly active
    // or when the text-turn bridge is unavailable.
    const preferRealtimeTypedFixture = Boolean(window.jarvisPhase9b)
      || typeof window.jarvis.sendTextTurn !== "function";
    if (preferRealtimeTypedFixture
      && canSendRealtimeText(status, connectGate.current?.isRunning ?? false)
      && activeController
      && activeController.activeConversationId === activeConversation.id
      && ownsActiveConversation()) {
      setDraft("");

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

    // Text-First Agent mode: send directly to the backend MAF Harness without requiring voice.
    if (typeof window.jarvis.sendTextTurn !== "function" || !ownsActiveConversation()) {
      setError("后端纯文本 Agent 尚未就绪，请先连接后端或语音会话。");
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

    setDraft("");
    setError(undefined);
    setPendingTurn({
      conversationId: activeConversation.id,
      userMessageId: crypto.randomUUID(),
      text
    });
    setTextTurnInFlight(true);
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
        setDraft(current => (current.trim().length === 0 ? text : current));
        setError(desktopActionMessage(reason));
      }
    } finally {
      setPendingTurn(current => (current?.conversationId === activeConversation.id ? undefined : current));
      setTextTurnInFlight(false);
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

  const popupNotification = notifications[0];
  const currentDate = new Intl.DateTimeFormat("zh-CN", {
    month: "long",
    day: "numeric",
    weekday: "long"
  }).format(new Date());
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
    <main className="jarvis-shell">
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
        <nav className="primary-nav">
          <button className="nav-item is-active" type="button" aria-current="page" aria-label="助手" onClick={() => scrollToPanel("assistant-panel")}>
            <Icon name="assistant" />
            <span>助手</span>
          </button>
          <button className="nav-item" type="button" aria-label="会话" onClick={() => scrollToPanel("conversation-panel")}>
            <Icon name="conversation" />
            <span>会话</span>
          </button>
          <button className="nav-item" type="button" aria-label="任务" onClick={() => scrollToPanel("task-panel")}>
            <Icon name="tasks" />
            <span>任务</span>
            {tasks.length > 0 ? <small>{tasks.length}</small> : null}
          </button>
          <button className="nav-item" type="button" aria-label="审批" onClick={() => scrollToPanel("approval-panel")}>
            <Icon name="approvals" />
            <span>审批</span>
            {approvals.length > 0 ? <small className="is-alert">{approvals.length}</small> : null}
          </button>
          <button className="nav-item" type="button" aria-label="设置" onClick={() => scrollToPanel("system-panel")}>
            <Icon name="settings" />
            <span>设置</span>
          </button>
        </nav>
        <div className="side-footer">
          <div className="avatar" aria-hidden="true">H</div>
          <span className={`presence-dot is-${backendConnectionState}`} />
        </div>
      </aside>

      <section className="workspace" id="assistant-panel">
        <header className="workspace-header">
          <div>
            <p className="eyebrow">JARVIS / PERSONAL ASSISTANT</p>
            <p className="workspace-context">{conversation?.title ?? "新的对话"}</p>
          </div>
          <div className="header-actions">
            <button
              className="icon-button notification-button"
              type="button"
              aria-label={`通知 ${notifications.length}`}
              onClick={() => scrollToPanel("notification-panel")}
            >
              <Icon name="bell" />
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
              <summary data-testid="phase9b-conversation-menu" aria-label="会话选项"><Icon name="chevron" /></summary>
              <div className="session-popover">
                <div className="session-popover-heading">
                  <strong>会话</strong>
                  <button
                    type="button"
                    data-testid="phase9b-create-conversation"
                    onClick={() => void createConversation()}
                  >
                    <Icon name="new" size={17} /> 新建
                  </button>
                </div>
                <label htmlFor="conversation-id">加载已有会话</label>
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
                    <small>最近会话</small>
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
          <section
            className={`assistant-presence ${conversation ? "has-conversation" : ""}`}
            aria-labelledby="assistant-heading"
          >
            <p className="date-line">{currentDate}</p>
            <p className="greeting">晚上好，Hobo</p>
            <h1 id="assistant-heading">有什么需要我处理？</h1>
            <button
              className={`voice-presence is-${status} is-${wakeState}`}
              data-wake-state={wakeState}
              type="button"
              onClick={toggleMicrophone}
              aria-label={status === "connected" ? wakeLabel : "连接 Realtime"}
            >
              <span className="waveform" aria-hidden="true">
                {waveformHeights.map((height, index) => (
                  <span key={`${height}-${index}`} style={{ height }} />
                ))}
              </span>
              <span className="voice-orb"><Icon name="microphone" size={24} /></span>
              <span className="waveform is-mirrored" aria-hidden="true">
                {waveformHeights.map((height, index) => (
                  <span key={`${height}-${index}`} style={{ height }} />
                ))}
              </span>
            </button>
            <p className="voice-label" aria-live="polite">{wakeLabel}</p>
            {device ? <p className="device-label">{desktopDeviceAudioLabel(device)}</p> : null}
          </section>

          {error ? (
            <div className="error-banner" role="alert">
              <span>{error}</span>
              <button type="button" onClick={() => setError(undefined)} aria-label="关闭错误提示">
                <Icon name="close" size={17} />
              </button>
            </div>
          ) : null}

          <section className="messages" id="conversation-panel" aria-label="Conversation messages">
            <div className="section-title-row">
              <div>
                <p className="section-kicker">当前会话</p>
                <h2>{conversation?.title ?? "还没有开始对话"}</h2>
              </div>
              {conversation ? (
                <span>
                  {conversation.messageCount + (pendingTurn && pendingTurn.conversationId === conversation.id ? 1 : 0)} 条消息
                </span>
              ) : null}
            </div>
            {(conversation?.messages.length ?? 0) > 0 || (pendingTurn && conversation && pendingTurn.conversationId === conversation.id) ? (
              <ol className="message-list">
                {conversation?.messages.map(message => {
                  const fromAssistant = message.role.toLowerCase() === "assistant";
                  return (
                    <li className={fromAssistant ? "is-assistant" : "is-user"} key={message.id}>
                      <div className="message-meta">
                        <span>{fromAssistant ? "JARVIS" : "你"}</span>
                        <small>{message.status}</small>
                      </div>
                      {fromAssistant
                        ? <MarkdownMessage content={message.text ?? "（无文字内容）"} />
                        : <p>{message.text ?? "（无文字内容）"}</p>}
                    </li>
                  );
                })}
                {pendingTurn && conversation && pendingTurn.conversationId === conversation.id ? (
                  <>
                    <li className="is-user is-pending" key={pendingTurn.userMessageId}>
                      <div className="message-meta">
                        <span>你</span>
                        <small>已发送</small>
                      </div>
                      <p>{pendingTurn.text}</p>
                    </li>
                    <li className="is-assistant is-thinking" key={`${pendingTurn.userMessageId}-thinking`} aria-live="polite">
                      <div className="message-meta">
                        <span>JARVIS</span>
                        <small>处理中…</small>
                      </div>
                      <div className="message-thinking">
                        <span className="thinking-dots" aria-hidden="true">
                          <span />
                          <span />
                          <span />
                        </span>
                        <span>Jarvis 正在思考并调用工具…</span>
                      </div>
                    </li>
                  </>
                ) : null}
              </ol>
            ) : (
              <div className="empty-conversation">
                <p>从一个问题开始，或说“贾维斯”唤醒语音。</p>
                <button type="button" onClick={() => void createConversation()}>
                  <Icon name="new" size={17} /> 创建会话
                </button>
              </div>
            )}
          </section>
        </div>

        <footer className="composer-wrap">
          <div className="agent-toolbar">
            <div className="agent-toolbar-group">
              <span className={`agent-mode-pill ${textTurnInFlight ? "is-busy" : status === "connected" ? "is-voice" : "is-text"}`}>
                {textTurnInFlight
                  ? "Agent 处理中…"
                  : status === "connected"
                    ? "语音 + 文本在线"
                    : "纯文本 Agent 就绪"}
              </span>
              <button
                type="button"
                className="agent-chip"
                onClick={() => setDraft("帮我整理今天 Outlook 和 Gmail 的未读邮件，按紧急待办、需回复、仅知悉、可归档分类，并标出截止时间。")}
              >
                整理未读邮件
              </button>
              <button
                type="button"
                className="agent-chip"
                onClick={() => setDraft("检查当前 Outlook 和 Gmail 邮箱连接状态")}
              >
                检查邮箱连接
              </button>
            </div>
            <div className="agent-toolbar-group">
              {typeof window.jarvis.selectWorkspaceDirectory === "function" ? (
                <button
                  type="button"
                  className="agent-chip"
                  onClick={() => void selectWorkspaceDirectory()}
                >
                  {workspaceRoot ? `目录：${workspaceLabel(workspaceRoot)}` : "选择工作目录"}
                </button>
              ) : null}
              {workspaceRoot ? (
                <>
                  <label className="agent-toggle">
                    <input
                      type="checkbox"
                      checked={allowWriteFiles}
                      onChange={event => setAllowWriteFiles(event.target.checked)}
                    />
                    可写(需审批)
                  </label>
                  <label className="agent-toggle">
                    <input
                      type="checkbox"
                      checked={allowRunCommands}
                      onChange={event => setAllowRunCommands(event.target.checked)}
                    />
                    命令(需审批)
                  </label>
                  <button
                    type="button"
                    className="agent-chip"
                    onClick={() => {
                      setWorkspaceRoot(undefined);
                      setAllowWriteFiles(false);
                      setAllowRunCommands(false);
                    }}
                  >
                    清除目录
                  </button>
                </>
              ) : null}
            </div>
          </div>
          <form className="composer" onSubmit={event => { event.preventDefault(); void sendTyped(); }}>
            <input
              aria-label="Typed message"
              data-testid="phase9b-fixture-input"
              value={draft}
              onChange={event => setDraft(event.target.value)}
              placeholder="直接输入任务或消息（无需开启语音，例如：帮我整理未读邮件）…"
            />
            <button
              className={`composer-mic ${!muted ? "is-listening" : ""}`}
              type="button"
              onClick={toggleMicrophone}
              disabled={status !== "connected"}
              aria-label={muted ? "唤醒麦克风" : "关闭麦克风"}
            >
              <Icon name="microphone" size={21} />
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
              ) || !draft.trim()}
              aria-label="发送文字"
            >
              <Icon name="send" size={20} />
            </button>
          </form>
          <div className="composer-note">
            <span>纯文本直接对话已就绪；输入 /task 任务描述 可直派后台任务（语音为可选项）</span>
            <button type="button" onClick={() => controller.current?.interrupt()} disabled={status !== "connected"}>
              停止回答
            </button>
          </div>
        </footer>
      </section>

      <aside className="action-center" aria-label="行动中心">
        <header className="action-header">
          <div>
            <p className="section-kicker">CONTROL PANEL</p>
            <h2>行动中心</h2>
          </div>
          <span className={`control-status is-${backendConnectionState}`}>
            <i /> {backendConnectionState === "connected" ? "已连接" : backendConnectionState}
          </span>
        </header>

        <div className="action-scroll">
          {emailAccounts.length > 0 ? (
            <section className="action-section email-accounts-section" id="email-panel" aria-label="Email Accounts">
              <div className="action-section-title">
                <h3>邮箱接入</h3>
                <button type="button" className="text-action" onClick={() => void refreshEmailAccounts()}>
                  刷新
                </button>
              </div>
              <div className="email-account-list">
                {emailAccounts.map(account => {
                  const label = account.provider === "outlook" ? "Outlook" : "Gmail";
                  const busy = emailBusyProvider === account.provider;
                  return (
                    <article className="email-account-item" key={account.provider}>
                      <div className="email-account-meta">
                        <strong>{label}</strong>
                        <small>
                          {account.connected
                            ? `已接入：${account.displayAddress ?? label}`
                            : account.oauthReady
                              ? "未接入（点击一键浏览器授权）"
                              : "未接入（待后端配置应用 ClientId）"}
                        </small>
                      </div>
                      <div className="email-account-actions">
                        {account.connected ? (
                          <button
                            type="button"
                            className="text-action"
                            disabled={busy}
                            onClick={() => void disconnectEmailAccount(account.provider)}
                          >
                            {busy ? "处理中…" : "断开"}
                          </button>
                        ) : (
                          <button
                            type="button"
                            className="agent-chip"
                            disabled={busy}
                            onClick={() => void connectEmailAccount(account.provider)}
                          >
                            {busy ? "打开中…" : `连接 ${label}`}
                          </button>
                        )}
                      </div>
                    </article>
                  );
                })}
              </div>
              {emailNotice ? <p className="email-account-note">{emailNotice}</p> : null}
              {emailMonitor ? (
                <div className="email-monitor-box">
                  <div className="email-monitor-head">
                    <strong>重要邮件定时巡检</strong>
                    <button
                      type="button"
                      className="agent-chip"
                      disabled={monitorBusy}
                      onClick={() => void runEmailMonitorNow()}
                    >
                      {monitorBusy ? "巡检中…" : "立即巡检"}
                    </button>
                  </div>
                  <div className="email-monitor-controls">
                    <label className="agent-toggle">
                      <input
                        type="checkbox"
                        checked={emailMonitor.enabled}
                        disabled={monitorBusy}
                        onChange={event => void saveEmailMonitorSettings({ enabled: event.target.checked })}
                      />
                      启用定时
                    </label>
                    <select
                      aria-label="巡检频率"
                      value={emailMonitor.intervalMinutes}
                      disabled={monitorBusy || !emailMonitor.enabled}
                      onChange={event => void saveEmailMonitorSettings({ intervalMinutes: Number(event.target.value) })}
                    >
                      <option value={5}>每 5 分钟</option>
                      <option value={10}>每 10 分钟</option>
                      <option value={15}>每 15 分钟</option>
                      <option value={30}>每 30 分钟</option>
                      <option value={60}>每 60 分钟</option>
                    </select>
                    <label className="agent-toggle">
                      <input
                        type="checkbox"
                        checked={emailMonitor.useAiClassification}
                        disabled={monitorBusy}
                        onChange={event => void saveEmailMonitorSettings({ useAiClassification: event.target.checked })}
                      />
                      AI 识别
                    </label>
                  </div>
                  {emailMonitor.lastSummary ? (
                    <small className="email-monitor-status">
                      {emailMonitor.lastCheckedAtMs
                        ? `${new Date(emailMonitor.lastCheckedAtMs).toLocaleTimeString("zh-CN", { hour12: false })} · `
                        : ""}
                      {emailMonitor.lastSummary}
                    </small>
                  ) : null}
                  {emailMonitor.lastError ? <small className="email-monitor-error">{emailMonitor.lastError}</small> : null}
                  {monitorNotice ? <p className="email-account-note">{monitorNotice}</p> : null}
                  <details className="email-monitor-rules">
                    <summary>VIP 发件人与关键词规则</summary>
                    <label>
                      <span>VIP 发件人（逗号分隔，命中直接紧急提醒）</span>
                      <input
                        value={vipInput}
                        onChange={event => setVipInput(event.target.value)}
                        placeholder="如 boss@company.com, @client.com"
                      />
                    </label>
                    <label>
                      <span>重要关键词（逗号分隔）</span>
                      <input
                        value={keywordInput}
                        onChange={event => setKeywordInput(event.target.value)}
                        placeholder="如 合同, 发票, 截止, Offer"
                      />
                    </label>
                    <button
                      type="button"
                      className="agent-chip"
                      disabled={monitorBusy}
                      onClick={() => void saveEmailMonitorSettings({
                        vipSenders: parseRuleTextList(vipInput),
                        importantKeywords: parseRuleTextList(keywordInput)
                      })}
                    >
                      保存规则
                    </button>
                  </details>
                </div>
              ) : null}
            </section>
          ) : null}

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
                      <span className="task-icon"><Icon name="tasks" size={18} /></span>
                      <div>
                        <strong>{task.goal ?? task.id}</strong>
                        <small>{taskStatusLabel(task.status)}</small>
                      </div>
                      <Icon name="chevron" size={16} />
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
                      <span className="task-icon"><Icon name="tasks" size={18} /></span>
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
                      <span className="task-icon"><Icon name="tasks" size={18} /></span>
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

          <section className="action-section approvals-section" id="approval-panel" aria-label="Approval Requests">
            <div className="action-section-title">
              <h3>待审批</h3>
              <span className={approvals.length > 0 ? "is-alert" : ""}>{approvals.length}</span>
            </div>
            {approvals.length > 0 ? (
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
                        <span><Icon name="approvals" size={19} /></span>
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
              </div>
            ) : <p className="empty-state">当前没有待审批操作</p>}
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
                <Icon name="diagnostics" size={16} />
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
              <Icon name="link" size={17} />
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
            <p className="section-kicker">新通知</p>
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
  );
}
