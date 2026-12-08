export type MobileExternalActionItem = {
  id: string;
  actionKind: string;
  provider: string;
  summary: string;
  status: string;
  payloadJson?: string | null;
};

export type MobileRoutineItem = {
  id: string;
  name: string;
  actionKind: string;
  scheduleKind: string;
  enabled: boolean;
  lastSummary?: string | null;
  lastError?: string | null;
};

export type MobileReminderItem = {
  id: string;
  title: string;
  dueAtMs?: number | null;
  status: string;
};

export type MobileUploadedAttachment = {
  id: string;
  fileName: string;
  contentType: string;
  isImage: boolean;
};

export interface MobilePanelsHttpSession {
  getJson<T>(path: string): Promise<T>;
  postJson<T>(path: string, body: unknown, idempotencyKey: string): Promise<T>;
}

export function formatMobileActionPreview(payloadJson?: string | null): string | null {
  if (!payloadJson || !payloadJson.trim()) {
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

export class MobileWorkspacePanelsClient {
  public constructor(
    private readonly session: MobilePanelsHttpSession,
    private readonly nextIdempotencyKey: () => string
  ) {}

  public async listPendingActions(): Promise<readonly MobileExternalActionItem[]> {
    const response = await this.session.getJson<{ items?: MobileExternalActionItem[] }>("/api/v1/actions?status=pending");
    return (response.items ?? []).filter(item => item.status === "pending");
  }

  public async approveAction(actionId: string, trustSkill = false): Promise<MobileExternalActionItem> {
    return this.session.postJson<MobileExternalActionItem>(
      `/api/v1/actions/${encodeURIComponent(actionId)}/approve`,
      { trustSkill },
      this.nextIdempotencyKey()
    );
  }

  public async rejectAction(actionId: string): Promise<MobileExternalActionItem> {
    return this.session.postJson<MobileExternalActionItem>(
      `/api/v1/actions/${encodeURIComponent(actionId)}/reject`,
      {},
      this.nextIdempotencyKey()
    );
  }

  public async listRoutines(): Promise<readonly MobileRoutineItem[]> {
    const response = await this.session.getJson<{ items?: MobileRoutineItem[] }>("/api/v1/routines");
    return response.items ?? [];
  }

  public async runRoutineNow(routineId: string): Promise<{ succeeded: boolean; summary: string; error?: string | null }> {
    return this.session.postJson<{ succeeded: boolean; summary: string; error?: string | null }>(
      `/api/v1/routines/${encodeURIComponent(routineId)}/run-now`,
      {},
      this.nextIdempotencyKey()
    );
  }

  public async listReminders(): Promise<readonly MobileReminderItem[]> {
    const response = await this.session.getJson<{ items?: MobileReminderItem[] }>("/api/v1/reminders?includeCompleted=false");
    return response.items ?? [];
  }

  public async completeReminder(reminderId: string): Promise<unknown> {
    return this.session.postJson(
      `/api/v1/reminders/${encodeURIComponent(reminderId)}/complete`,
      {},
      this.nextIdempotencyKey()
    );
  }

  public async dismissReminder(reminderId: string): Promise<unknown> {
    return this.session.postJson(
      `/api/v1/reminders/${encodeURIComponent(reminderId)}/dismiss`,
      {},
      this.nextIdempotencyKey()
    );
  }

  public async uploadAttachment(input: {
    fileName: string;
    contentType: string;
    base64Data: string;
    conversationId?: string | null;
  }): Promise<MobileUploadedAttachment> {
    return this.session.postJson<MobileUploadedAttachment>(
      "/api/v1/attachments",
      {
        fileName: input.fileName,
        contentType: input.contentType,
        base64Data: input.base64Data,
        conversationId: input.conversationId ?? null
      },
      this.nextIdempotencyKey()
    );
  }
}
