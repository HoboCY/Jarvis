import { contextBridge, ipcRenderer } from "electron";
import { mapWakeWordErrorCode } from "../wake-word-error.js";
import { normalizeDesktopActionFailure, unwrapDesktopIpcResult } from "../renderer/desktop-ipc.js";

function invoke<T>(channel: string, ...args: unknown[]): Promise<T> {
  return ipcRenderer.invoke(channel, ...args)
    .then(value => unwrapDesktopIpcResult<T>(value))
    .catch(reason => {
      throw normalizeDesktopActionFailure(reason);
    });
}

const jarvisApi = {
  getAppVersion: (): Promise<string> => invoke("app:getVersion"),
  getDiagnostics: (): Promise<unknown> => invoke("backend:getDiagnostics"),
  getDesktopDevice: (): Promise<unknown> => invoke("backend:getDesktopDevice"),
  createMobilePairing: (input: {
    deviceName: string;
    platform: string;
    capabilities?: string[];
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:createMobilePairing", input),
  createConversation: (input: { title?: string | null; idempotencyKey: string }): Promise<unknown> =>
    invoke("backend:createConversation", input),
  listConversations: (limit = 20): Promise<unknown> =>
    invoke("backend:listConversations", { limit }),
  getConversation: (conversationId: string): Promise<unknown> =>
    invoke("backend:getConversation", { conversationId }),
  getConversationSelection: (): Promise<unknown> => invoke("conversationSelection:get"),
  setConversationSelection: (conversationId: string): Promise<unknown> =>
    invoke("conversationSelection:set", { conversationId }),
  clearConversationSelection: (): Promise<void> => invoke("conversationSelection:clear"),
  addTypedMessage: (input: {
    conversationId: string;
    clientRequestId: string;
    text: string;
    realtimeSessionId?: string;
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:addTypedMessage", input),
  getVoiceTurn: (conversationId: string, turnId: string): Promise<unknown> => invoke("backend:getVoiceTurn", { conversationId, turnId }),
  sendTextTurn: (input: {
    realtimeSessionId?: string;
    conversationId: string;
    clientRequestId: string;
    text: string;
    preferredDeviceId?: string | null;
    allowedRoots?: string[];
    allowWriteFiles?: boolean;
    allowRunCommands?: boolean;
    allowNetwork?: boolean;
    attachmentIds?: string[];
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:sendTextTurn", input),
  selectWorkspaceDirectory: (): Promise<{ canceled: boolean; path?: string }> =>
    invoke("desktop:selectWorkspaceDirectory"),
  listEmailAccounts: (): Promise<unknown> =>
    invoke("backend:listEmailAccounts"),
  connectEmailAccount: (provider: "outlook" | "gmail"): Promise<{ opened: boolean; provider: string; expiresAtMs?: number }> =>
    invoke("backend:connectEmailAccount", { provider }),
  disconnectEmailAccount: (provider: "outlook" | "gmail"): Promise<unknown> =>
    invoke("backend:disconnectEmailAccount", { provider }),
  getEmailMonitor: (): Promise<unknown> =>
    invoke("backend:getEmailMonitor"),
  updateEmailMonitor: (input: {
    enabled: boolean;
    intervalMinutes: number;
    maxEmailsPerCheck: number;
    useAiClassification: boolean;
    vipSenders: string[];
    importantKeywords: string[];
    autoMarkReadOnList?: boolean;
  }): Promise<unknown> => invoke("backend:updateEmailMonitor", input),
  runEmailMonitorNow: (): Promise<unknown> =>
    invoke("backend:runEmailMonitorNow"),
  listMcpServers: (): Promise<unknown> =>
    invoke("backend:listMcpServers"),
  createMcpServer: (input: {
    name: string;
    transport: "stdio" | "http";
    enabled: boolean;
    command?: string | null;
    args?: string[];
    env?: Record<string, string> | null;
    endpointUrl?: string | null;
    headers?: Record<string, string> | null;
    toolPolicy: "readOnlyAutoApprove" | "allowAll" | "disabled";
    timeoutSeconds: number;
  }): Promise<unknown> => invoke("backend:createMcpServer", input),
  updateMcpServer: (input: {
    serverId: string;
    name: string;
    transport: "stdio" | "http";
    enabled: boolean;
    command?: string | null;
    args?: string[];
    env?: Record<string, string> | null;
    endpointUrl?: string | null;
    headers?: Record<string, string> | null;
    toolPolicy: "readOnlyAutoApprove" | "allowAll" | "disabled";
    timeoutSeconds: number;
  }): Promise<unknown> => invoke("backend:updateMcpServer", input),
  deleteMcpServer: (serverId: string): Promise<unknown> =>
    invoke("backend:deleteMcpServer", { serverId }),
  testMcpServer: (serverId: string): Promise<unknown> =>
    invoke("backend:testMcpServer", { serverId }),
  listExternalActions: (): Promise<unknown> =>
    invoke("backend:listExternalActions"),
  approveExternalAction: (actionId: string, trustSkill = false): Promise<unknown> =>
    invoke("backend:approveExternalAction", { actionId, trustSkill }),
  rejectExternalAction: (actionId: string): Promise<unknown> =>
    invoke("backend:rejectExternalAction", { actionId }),
  listRoutines: (): Promise<unknown> =>
    invoke("backend:listRoutines"),
  createRoutine: (input: {
    name: string;
    actionKind: "dailyBriefing" | "agentPrompt" | "skill";
    scheduleKind: "daily" | "weekdays" | "weekly" | "intervalMinutes";
    prompt?: string | null;
    hourOfDay: number;
    minuteOfHour: number;
    dayOfWeek?: number | null;
    intervalMinutes?: number | null;
    enabled: boolean;
    skillId?: string | null;
    skillSlug?: string | null;
    skillArgumentsJson?: string | null;
  }): Promise<unknown> => invoke("backend:createRoutine", input),
  updateRoutine: (input: {
    routineId: string;
    name: string;
    actionKind: "dailyBriefing" | "agentPrompt" | "skill";
    scheduleKind: "daily" | "weekdays" | "weekly" | "intervalMinutes";
    prompt?: string | null;
    hourOfDay: number;
    minuteOfHour: number;
    dayOfWeek?: number | null;
    intervalMinutes?: number | null;
    enabled: boolean;
    skillId?: string | null;
    skillSlug?: string | null;
    skillArgumentsJson?: string | null;
  }): Promise<unknown> => invoke("backend:updateRoutine", input),
  deleteRoutine: (routineId: string): Promise<unknown> =>
    invoke("backend:deleteRoutine", { routineId }),
  runRoutineNow: (routineId: string): Promise<unknown> =>
    invoke("backend:runRoutineNow", { routineId }),
  listMemoryFacts: (query?: string): Promise<unknown> =>
    invoke("backend:listMemoryFacts", { query }),
  retractMemoryFact: (memoryId: string): Promise<unknown> =>
    invoke("backend:retractMemoryFact", { memoryId }),
  getKnowledgeStatus: (): Promise<unknown> =>
    invoke("backend:getKnowledgeStatus"),
  reindexKnowledge: (): Promise<unknown> =>
    invoke("backend:reindexKnowledge"),
  searchKnowledge: (input: {
    query: string;
    topK?: number;
    sourceKind?: string | null;
    tag?: string | null;
  }): Promise<unknown> =>
    invoke("backend:searchKnowledge", input),
  listKnowledgeDocuments: (input?: {
    sourceKind?: string | null;
    tag?: string | null;
    limit?: number;
  }): Promise<unknown> =>
    invoke("backend:listKnowledgeDocuments", input ?? {}),
  getKnowledgeDocument: (documentId: string): Promise<unknown> =>
    invoke("backend:getKnowledgeDocument", { documentId }),
  createKnowledgeNote: (input: {
    title: string;
    content: string;
    tags?: string[];
  }): Promise<unknown> =>
    invoke("backend:createKnowledgeNote", input),
  updateKnowledgeNote: (input: {
    documentId: string;
    title: string;
    content: string;
    tags?: string[];
  }): Promise<unknown> =>
    invoke("backend:updateKnowledgeNote", input),
  uploadKnowledgeDocument: (input: {
    fileName: string;
    contentType: string;
    base64Data: string;
    title?: string | null;
    tags?: string[];
  }): Promise<unknown> =>
    invoke("backend:uploadKnowledgeDocument", input),
  ingestAttachmentToKnowledge: (input: {
    attachmentId: string;
    title?: string | null;
    tags?: string[];
  }): Promise<unknown> =>
    invoke("backend:ingestAttachmentToKnowledge", input),
  deleteKnowledgeDocument: (documentId: string): Promise<unknown> =>
    invoke("backend:deleteKnowledgeDocument", { documentId }),
  listKnowledgeFolders: (): Promise<unknown> =>
    invoke("backend:listKnowledgeFolders"),
  createKnowledgeFolder: (input: {
    name: string;
    rootPath: string;
    includeExtensions?: string[];
    enabled?: boolean;
    autoSyncIntervalMinutes?: number;
  }): Promise<unknown> =>
    invoke("backend:createKnowledgeFolder", input),
  updateKnowledgeFolder: (input: {
    sourceId: string;
    name: string;
    rootPath: string;
    includeExtensions?: string[];
    enabled?: boolean;
    autoSyncIntervalMinutes?: number;
  }): Promise<unknown> =>
    invoke("backend:updateKnowledgeFolder", input),
  deleteKnowledgeFolder: (sourceId: string): Promise<unknown> =>
    invoke("backend:deleteKnowledgeFolder", { sourceId }),
  syncKnowledgeFolder: (sourceId: string): Promise<unknown> =>
    invoke("backend:syncKnowledgeFolder", { sourceId }),
  readClipboardText: (): Promise<{ text: string }> =>
    invoke("desktop:readClipboardText"),
  readClipboardPayload: (): Promise<unknown> =>
    invoke("desktop:readClipboardPayload"),
  listCaptureSources: (): Promise<unknown> =>
    invoke("desktop:listCaptureSources"),
  captureScreen: (input?: { sourceId?: string; hideWindow?: boolean }): Promise<unknown> =>
    invoke("desktop:captureScreen", input ?? {}),
  openScreenRecordingSettings: (): Promise<{ opened: boolean }> =>
    invoke("desktop:openScreenRecordingSettings"),
  getShortcuts: (): Promise<unknown> =>
    invoke("desktop:getShortcuts"),
  updateShortcuts: (input: {
    enabled: boolean;
    toggleWindow: string;
    captureScreen: string;
    pasteClipboard: string;
  }): Promise<unknown> => invoke("desktop:updateShortcuts", input),
  onQuickAction: (listener: (payload: {
    action: "focusComposer" | "attachCapturedImage" | "pasteClipboard" | "captureError";
    fileName?: string;
    contentType?: string;
    base64Data?: string;
    errorCode?: string;
  }) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, value: unknown): void => {
      if (typeof value !== "object" || value === null || Array.isArray(value)) {
        return;
      }
      const record = value as Record<string, unknown>;
      if (
        record.action !== "focusComposer"
        && record.action !== "attachCapturedImage"
        && record.action !== "pasteClipboard"
        && record.action !== "captureError"
      ) {
        return;
      }
      listener({
        action: record.action,
        ...(typeof record.fileName === "string" ? { fileName: record.fileName } : {}),
        ...(typeof record.contentType === "string" ? { contentType: record.contentType } : {}),
        ...(typeof record.base64Data === "string" ? { base64Data: record.base64Data } : {}),
        ...(typeof record.errorCode === "string" ? { errorCode: record.errorCode } : {})
      });
    };
    ipcRenderer.on("desktop:quickAction", handler);
    return () => ipcRenderer.removeListener("desktop:quickAction", handler);
  },
  uploadAttachment: (input: {
    fileName: string;
    contentType: string;
    base64Data: string;
    conversationId?: string | null;
  }): Promise<unknown> => invoke("backend:uploadAttachment", input),
  deleteAttachment: (attachmentId: string): Promise<unknown> =>
    invoke("backend:deleteAttachment", { attachmentId }),
  listProjectProfiles: (): Promise<unknown> =>
    invoke("backend:listProjectProfiles"),
  createProjectProfile: (input: {
    name: string;
    rootPath: string;
    description?: string | null;
    allowWriteFiles: boolean;
    allowRunCommands: boolean;
    allowNetwork: boolean;
    isDefault: boolean;
  }): Promise<unknown> => invoke("backend:createProjectProfile", input),
  updateProjectProfile: (input: {
    profileId: string;
    name: string;
    rootPath: string;
    description?: string | null;
    allowWriteFiles: boolean;
    allowRunCommands: boolean;
    allowNetwork: boolean;
    isDefault: boolean;
  }): Promise<unknown> => invoke("backend:updateProjectProfile", input),
  deleteProjectProfile: (profileId: string): Promise<unknown> =>
    invoke("backend:deleteProjectProfile", { profileId }),
  listSkills: (): Promise<unknown> =>
    invoke("backend:listSkills"),
  createSkill: (input: {
    slug: string;
    title: string;
    description: string;
    instructionsMarkdown: string;
    runtimeKind: "none" | "python3" | "node" | "bash";
    scriptContent?: string | null;
    requiredSecrets?: string[];
    trustMode?: "requireApproval" | "trustedAutoRun";
    enabled: boolean;
  }): Promise<unknown> => invoke("backend:createSkill", input),
  updateSkill: (input: {
    skillId: string;
    slug: string;
    title: string;
    description: string;
    instructionsMarkdown: string;
    runtimeKind: "none" | "python3" | "node" | "bash";
    scriptContent?: string | null;
    requiredSecrets?: string[];
    trustMode?: "requireApproval" | "trustedAutoRun";
    enabled: boolean;
  }): Promise<unknown> => invoke("backend:updateSkill", input),
  deleteSkill: (skillId: string): Promise<unknown> =>
    invoke("backend:deleteSkill", { skillId }),
  runSkill: (input: {
    skillId: string;
    argumentsJson?: string | null;
    workingDirectory?: string | null;
  }): Promise<unknown> => invoke("backend:runSkill", input),
  listSecrets: (): Promise<unknown> =>
    invoke("backend:listSecrets"),
  upsertSecret: (input: {
    name: string;
    value: string;
    description?: string | null;
  }): Promise<unknown> => invoke("backend:upsertSecret", input),
  deleteSecret: (name: string): Promise<unknown> =>
    invoke("backend:deleteSecret", { name }),
  createRealtimeClientSecret: (input: {
    conversationId: string;
    deviceId: string;
    preferredVoice?: string | null;
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:createRealtimeClientSecret", input),
  realtimeConnected: (input: {
    sessionId: string;
    externalSessionId: string;
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:realtimeConnected", input),
  realtimeEnded: (input: {
    sessionId: string;
    reason: string;
    status: "rotated" | "disconnected" | "failed";
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:realtimeEnded", input),
  ingestRealtimeEvents: (input: {
    conversationId: string;
    events: unknown[];
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:ingestRealtimeEvents", input),
  delegateTask: (input: {
    conversationId: string;
    goal: string;
    expectedOutput?: string | null;
    requiredCapabilities: string[];
    preferredDeviceId?: string | null;
    sourceMessageIds: string[];
    attachmentRefs: string[];
    capabilityEnvelope: {
      readFiles: boolean;
      writeFiles: boolean;
      runCommands: boolean;
      network: boolean;
      allowedRoots: string[];
    } | null;
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:delegateTask", input),
  getTaskStatus: (taskId: string): Promise<unknown> =>
    invoke("backend:getTaskStatus", { taskId }),
  submitTaskUserInput: (input: {
    taskId: string;
    requestId: string;
    executionId?: string;
    requestIdIsString?: boolean;
    answers: Record<string, { answers: string[] }>;
    idempotencyKey: string;
  }): Promise<{
    taskId: string;
    executionId: string;
    requestId: string;
    accepted: boolean;
    status: "queued" | "assigned" | "running" | "waitingForApproval" | "waitingForUserInput" | "recovering" | "cancellationRequested" | "succeeded" | "failed" | "cancelled";
    executionStatus: "assigned" | "running" | "waitingForApproval" | "recovering" | "succeeded" | "failed" | "cancelled" | "waitingForUserInput";
  }> => invoke("backend:submitTaskUserInput", input),
  cancelTask: (input: { taskId: string; idempotencyKey: string }): Promise<unknown> =>
    invoke("backend:cancelTask", input),
  rememberFact: (input: {
    key: string;
    value: string;
    sourceMessageId: string;
    sensitive: boolean;
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:rememberFact", input),
  getTasks: (input?: {
    conversationId?: string;
    cursor?: string;
    status?: "queued" | "assigned" | "running" | "waitingForApproval" | "waitingForUserInput" | "recovering" | "cancellationRequested";
  }): Promise<unknown> =>
    invoke("backend:getTasks", input ?? {}),
  getNotifications: (conversationId?: string): Promise<unknown> =>
    invoke("backend:getNotifications", { conversationId }),
  markNotificationDelivered: (input: { notificationId: string; idempotencyKey: string }): Promise<unknown> =>
    invoke("backend:deliveredNotification", input),
  markNotificationRead: (input: { notificationId: string; idempotencyKey: string }): Promise<unknown> =>
    invoke("backend:readNotification", input),
  dismissNotification: (input: { notificationId: string; idempotencyKey: string }): Promise<unknown> =>
    invoke("backend:dismissNotification", input),
  applyNotificationAction: (input: { notificationId: string; actionId: "acknowledge"; idempotencyKey: string }): Promise<unknown> =>
    invoke("backend:applyNotificationAction", input),
  getApprovals: (): Promise<unknown> =>
    invoke("backend:getApprovals"),
  getBackendConnectionState: (): Promise<unknown> =>
    invoke("backend:getConnectionState"),
  decideApproval: (input: {
    approvalId: string;
    decision: "approve" | "deny";
    scope: "once" | "taskSession";
    clientRequestId: string;
    idempotencyKey: string;
  }): Promise<unknown> => invoke("backend:decideApproval", input),
  startWakeWordDetection: (keyword: string): Promise<void> =>
    invoke("wake-word:start", { keyword }),
  stopWakeWordDetection: (): Promise<void> =>
    invoke("wake-word:stop"),
  onWakeWordDetected: (listener: () => void): (() => void) => {
    const handler = (): void => listener();
    ipcRenderer.on("wake-word:detected", handler);
    return () => ipcRenderer.removeListener("wake-word:detected", handler);
  },
  onWakeWordError: (listener: (message: string) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, value: unknown): void => {
      listener(mapWakeWordErrorCode(value));
    };
    ipcRenderer.on("wake-word:error", handler);
    return () => ipcRenderer.removeListener("wake-word:error", handler);
  },
  onBackendEvent: (listener: (event: unknown) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, value: unknown): void => listener(value);
    ipcRenderer.on("backend:event", handler);
    return () => ipcRenderer.removeListener("backend:event", handler);
  },
  onBackendConnectionState: (listener: (event: unknown) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, value: unknown): void => listener(value);
    ipcRenderer.on("backend:connectionState", handler);
    return () => ipcRenderer.removeListener("backend:connectionState", handler);
  },
  acknowledgeShutdown: (input: {
    requestId: string;
    status: "completed" | "failed";
  }): Promise<void> => invoke("app:shutdownAcknowledged", input),
  onPrepareShutdown: (listener: (value: { requestId: string }) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, value: unknown): void => {
      if (typeof value !== "object" || value === null || Array.isArray(value)) {
        return;
      }
      const input = value as Record<string, unknown>;
      if (Object.keys(input).length !== 1 || typeof input.requestId !== "string") {
        return;
      }
      listener({ requestId: input.requestId });
    };
    ipcRenderer.on("app:prepareShutdown", handler);
    return () => ipcRenderer.removeListener("app:prepareShutdown", handler);
  }
};

contextBridge.exposeInMainWorld("jarvis", jarvisApi);

if (process.argv.includes("--phase9b-observe-realtime")) {
  contextBridge.exposeInMainWorld("jarvisPhase9b", {
    observeRealtimeConnection: (value: unknown): Promise<void> => invoke("phase9b:observeRealtimeConnection", value),
    getRealtimeRotationPolicy: (): Promise<{ rotationAfterMs: number } | null> =>
      invoke("phase9b:getRealtimeRotationPolicy"),
    pauseSignalR: (): Promise<"paused" | "disconnected"> => invoke("phase9b:pauseSignalR"),
    resumeSignalR: (): Promise<"connected" | "disconnected" | "paused"> => invoke("phase9b:resumeSignalR"),
    getSignalRState: (): Promise<"connecting" | "connected" | "reconnecting" | "disconnected" | "paused"> =>
      invoke("phase9b:getSignalRState")
  });
}
