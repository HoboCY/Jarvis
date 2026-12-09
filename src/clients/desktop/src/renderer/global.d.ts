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
      attachmentIds?: string[];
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
    listMcpServers?: () => Promise<unknown>;
    createMcpServer?: (input: {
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
    }) => Promise<unknown>;
    updateMcpServer?: (input: {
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
    }) => Promise<unknown>;
    deleteMcpServer?: (serverId: string) => Promise<unknown>;
    testMcpServer?: (serverId: string) => Promise<unknown>;
    listExternalActions?: () => Promise<unknown>;
    approveExternalAction?: (actionId: string, trustSkill?: boolean) => Promise<unknown>;
    rejectExternalAction?: (actionId: string) => Promise<unknown>;
    listRoutines?: () => Promise<unknown>;
    createRoutine?: (input: {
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
    }) => Promise<unknown>;
    updateRoutine?: (input: {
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
    }) => Promise<unknown>;
    deleteRoutine?: (routineId: string) => Promise<unknown>;
    runRoutineNow?: (routineId: string) => Promise<unknown>;
    listMemoryFacts?: (query?: string) => Promise<unknown>;
    retractMemoryFact?: (memoryId: string) => Promise<unknown>;
    getKnowledgeStatus?: () => Promise<unknown>;
    reindexKnowledge?: () => Promise<unknown>;
    searchKnowledge?: (input: {
      query: string;
      topK?: number;
      sourceKind?: string | null;
      tag?: string | null;
    }) => Promise<unknown>;
    listKnowledgeDocuments?: (input?: {
      sourceKind?: string | null;
      tag?: string | null;
      limit?: number;
    }) => Promise<unknown>;
    getKnowledgeDocument?: (documentId: string) => Promise<unknown>;
    createKnowledgeNote?: (input: {
      title: string;
      content: string;
      tags?: string[];
    }) => Promise<unknown>;
    updateKnowledgeNote?: (input: {
      documentId: string;
      title: string;
      content: string;
      tags?: string[];
    }) => Promise<unknown>;
    uploadKnowledgeDocument?: (input: {
      fileName: string;
      contentType: string;
      base64Data: string;
      title?: string | null;
      tags?: string[];
    }) => Promise<unknown>;
    ingestAttachmentToKnowledge?: (input: {
      attachmentId: string;
      title?: string | null;
      tags?: string[];
    }) => Promise<unknown>;
    deleteKnowledgeDocument?: (documentId: string) => Promise<unknown>;
    listKnowledgeFolders?: () => Promise<unknown>;
    createKnowledgeFolder?: (input: {
      name: string;
      rootPath: string;
      includeExtensions?: string[];
      enabled?: boolean;
      autoSyncIntervalMinutes?: number;
    }) => Promise<unknown>;
    updateKnowledgeFolder?: (input: {
      sourceId: string;
      name: string;
      rootPath: string;
      includeExtensions?: string[];
      enabled?: boolean;
      autoSyncIntervalMinutes?: number;
    }) => Promise<unknown>;
    deleteKnowledgeFolder?: (sourceId: string) => Promise<unknown>;
    syncKnowledgeFolder?: (sourceId: string) => Promise<unknown>;
    readClipboardText?: () => Promise<{ text: string }>;
    readClipboardPayload?: () => Promise<
      | {
        kind: "image";
        fileName: string;
        contentType: string;
        base64Data: string;
        width: number;
        height: number;
        text?: string;
      }
      | { kind: "text"; text: string }
      | { kind: "empty" }
    >;
    listCaptureSources?: () => Promise<
      | { ok: true; sources: Array<{ id: string; name: string; kind: "screen" | "window"; thumbnailDataUrl: string }> }
      | { ok: false; errorCode: string }
    >;
    captureScreen?: (input?: { sourceId?: string; hideWindow?: boolean }) => Promise<
      | { ok: true; fileName: string; contentType: string; base64Data: string; width: number; height: number; sourceName: string }
      | { ok: false; errorCode: string }
    >;
    openScreenRecordingSettings?: () => Promise<{ opened: boolean }>;
    getShortcuts?: () => Promise<{
      config: {
        schemaVersion: 1;
        enabled: boolean;
        toggleWindow: string;
        captureScreen: string;
        pasteClipboard: string;
        updatedAt: string;
      };
      registered: { toggleWindow: boolean; captureScreen: boolean; pasteClipboard: boolean };
      screenPermission: string;
    }>;
    updateShortcuts?: (input: {
      enabled: boolean;
      toggleWindow: string;
      captureScreen: string;
      pasteClipboard: string;
    }) => Promise<{
      config: {
        schemaVersion: 1;
        enabled: boolean;
        toggleWindow: string;
        captureScreen: string;
        pasteClipboard: string;
        updatedAt: string;
      };
      registered: { toggleWindow: boolean; captureScreen: boolean; pasteClipboard: boolean };
      screenPermission: string;
    }>;
    onQuickAction?: (listener: (payload: {
      action: "focusComposer" | "attachCapturedImage" | "pasteClipboard" | "captureError";
      fileName?: string;
      contentType?: string;
      base64Data?: string;
      errorCode?: string;
    }) => void) => () => void;
    uploadAttachment?: (input: {
      fileName: string;
      contentType: string;
      base64Data: string;
      conversationId?: string | null;
    }) => Promise<unknown>;
    deleteAttachment?: (attachmentId: string) => Promise<unknown>;
    listProjectProfiles?: () => Promise<unknown>;
    createProjectProfile?: (input: {
      name: string;
      rootPath: string;
      description?: string | null;
      allowWriteFiles: boolean;
      allowRunCommands: boolean;
      allowNetwork: boolean;
      isDefault: boolean;
    }) => Promise<unknown>;
    updateProjectProfile?: (input: {
      profileId: string;
      name: string;
      rootPath: string;
      description?: string | null;
      allowWriteFiles: boolean;
      allowRunCommands: boolean;
      allowNetwork: boolean;
      isDefault: boolean;
    }) => Promise<unknown>;
    deleteProjectProfile?: (profileId: string) => Promise<unknown>;
    listSkills?: () => Promise<unknown>;
    createSkill?: (input: {
      slug: string;
      title: string;
      description: string;
      instructionsMarkdown: string;
      runtimeKind: "none" | "python3" | "node" | "bash";
      scriptContent?: string | null;
      requiredSecrets?: string[];
      trustMode?: "requireApproval" | "trustedAutoRun";
      enabled: boolean;
    }) => Promise<unknown>;
    updateSkill?: (input: {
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
    }) => Promise<unknown>;
    deleteSkill?: (skillId: string) => Promise<unknown>;
    runSkill?: (input: {
      skillId: string;
      argumentsJson?: string | null;
      workingDirectory?: string | null;
    }) => Promise<unknown>;
    listSecrets?: () => Promise<unknown>;
    upsertSecret?: (input: {
      name: string;
      value: string;
      description?: string | null;
    }) => Promise<unknown>;
    deleteSecret?: (name: string) => Promise<unknown>;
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
