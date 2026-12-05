interface Window {
  jarvisPhase9b?: {
    observeRealtimeConnection: (value: {
      realtimeSessionId: string;
      peerConnectionState: RTCPeerConnectionState;
      remoteAudioTrackCount: number;
      liveRemoteAudioTrackCount: number;
    }) => Promise<void>;
    getRealtimeRotationPolicy?: () => Promise<{ rotationAfterMs: number } | null>;
    pauseSignalR?: () => Promise<"paused" | "disconnected">;
    resumeSignalR?: () => Promise<"connected" | "disconnected" | "paused">;
    getSignalRState?: () => Promise<"connecting" | "connected" | "reconnecting" | "disconnected" | "paused">;
  };
  jarvis: {
    getAppVersion: () => Promise<string>;
    getDiagnostics: () => Promise<unknown>;
    getDesktopDevice: () => Promise<unknown>;
    createMobilePairing: (input: {
      deviceName: string;
      platform: string;
      capabilities?: string[];
      idempotencyKey: string;
    }) => Promise<unknown>;
    createConversation: (input: { title?: string | null; idempotencyKey: string }) => Promise<unknown>;
    listConversations?: (limit?: number) => Promise<unknown>;
    getConversation: (conversationId: string) => Promise<unknown>;
    getConversationSelection: () => Promise<unknown>;
    setConversationSelection: (conversationId: string) => Promise<unknown>;
    clearConversationSelection: () => Promise<void>;
    addTypedMessage: (input: {
      conversationId: string;
      clientRequestId: string;
      text: string;
      realtimeSessionId?: string;
      idempotencyKey: string;
    }) => Promise<unknown>;
    getVoiceTurn: (conversationId: string, turnId: string) => Promise<unknown>;
    sendTextTurn?: (input: {
      realtimeSessionId?: string;
      conversationId: string;
      clientRequestId: string;
      text: string;
      preferredDeviceId?: string | null;
      allowedRoots?: string[];
      allowWriteFiles?: boolean;
      allowRunCommands?: boolean;
      allowNetwork?: boolean;
      idempotencyKey: string;
    }) => Promise<unknown>;
    selectWorkspaceDirectory?: () => Promise<{ canceled: boolean; path?: string }>;
    listEmailAccounts?: () => Promise<unknown>;
    connectEmailAccount?: (provider: "outlook" | "gmail") => Promise<{ opened: boolean; provider: string; expiresAtMs?: number }>;
    disconnectEmailAccount?: (provider: "outlook" | "gmail") => Promise<unknown>;
    getEmailMonitor?: () => Promise<unknown>;
    updateEmailMonitor?: (input: {
      enabled: boolean;
      intervalMinutes: number;
      maxEmailsPerCheck: number;
      useAiClassification: boolean;
      vipSenders: string[];
      importantKeywords: string[];
      autoMarkReadOnList?: boolean;
    }) => Promise<unknown>;
    runEmailMonitorNow?: () => Promise<unknown>;
    createRealtimeClientSecret: (input: {
      conversationId: string;
      deviceId: string;
      preferredVoice?: string | null;
      idempotencyKey: string;
    }) => Promise<unknown>;
    realtimeConnected: (input: {
      sessionId: string;
      externalSessionId: string;
      idempotencyKey: string;
    }) => Promise<unknown>;
    realtimeEnded: (input: {
      sessionId: string;
      reason: string;
      status: "rotated" | "disconnected" | "failed";
      idempotencyKey: string;
    }) => Promise<unknown>;
    ingestRealtimeEvents: (input: {
      conversationId: string;
      events: unknown[];
      idempotencyKey: string;
    }) => Promise<unknown>;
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
    }) => Promise<unknown>;
    getTaskStatus: (taskId: string) => Promise<unknown>;
    submitTaskUserInput: (input: {
      taskId: string;
      requestId: string;
      executionId?: string;
      requestIdIsString?: boolean;
      answers: Record<string, { answers: string[] }>;
      idempotencyKey: string;
    }) => Promise<{
      taskId: string;
      executionId: string;
      requestId: string;
      accepted: boolean;
      status: "queued" | "assigned" | "running" | "waitingForApproval" | "waitingForUserInput" | "recovering" | "cancellationRequested" | "succeeded" | "failed" | "cancelled";
      executionStatus: "assigned" | "running" | "waitingForApproval" | "recovering" | "succeeded" | "failed" | "cancelled" | "waitingForUserInput";
    }>;
    cancelTask: (input: { taskId: string; idempotencyKey: string }) => Promise<unknown>;
    rememberFact: (input: {
      key: string;
      value: string;
      sourceMessageId: string;
      sensitive: boolean;
      idempotencyKey: string;
    }) => Promise<unknown>;
    getTasks: (input?: {
      conversationId?: string;
      cursor?: string;
      status?: "queued" | "assigned" | "running" | "waitingForApproval" | "waitingForUserInput" | "recovering" | "cancellationRequested";
    }) => Promise<unknown>;
    getNotifications: (conversationId?: string) => Promise<unknown>;
    markNotificationDelivered: (input: { notificationId: string; idempotencyKey: string }) => Promise<unknown>;
    markNotificationRead: (input: { notificationId: string; idempotencyKey: string }) => Promise<unknown>;
    dismissNotification: (input: { notificationId: string; idempotencyKey: string }) => Promise<unknown>;
    applyNotificationAction: (input: { notificationId: string; actionId: "acknowledge"; idempotencyKey: string }) => Promise<unknown>;
    getApprovals: () => Promise<unknown>;
    getBackendConnectionState: () => Promise<unknown>;
    decideApproval: (input: {
      approvalId: string;
      decision: "approve" | "deny";
      scope: "once" | "taskSession";
      clientRequestId: string;
      idempotencyKey: string;
    }) => Promise<unknown>;
    startWakeWordDetection: (keyword: string) => Promise<void>;
    stopWakeWordDetection: () => Promise<void>;
    onWakeWordDetected: (listener: () => void) => () => void;
    onWakeWordError: (listener: (message: string) => void) => () => void;
    onBackendEvent: (listener: (event: unknown) => void) => () => void;
    onBackendConnectionState: (listener: (event: unknown) => void) => () => void;
    acknowledgeShutdown: (input: {
      requestId: string;
      status: "completed" | "failed";
    }) => Promise<void>;
    onPrepareShutdown: (listener: (value: { requestId: string }) => void) => () => void;
  };
}
