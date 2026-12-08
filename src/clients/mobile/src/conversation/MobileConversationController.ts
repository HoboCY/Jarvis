export type MobileConversation = { id: string };

export interface MobileConversationBackend {
  createConversation: (title?: string | null) => Promise<MobileConversation>;
  getConversation: (conversationId: string) => Promise<MobileConversation>;
  sendTextTurn: (conversationId: string, request: MobileTypedMessageRequest, idempotencyKey: string) => Promise<{ assistantText: string }>;
}

export type MobileTypedMessageRequest = {
  clientRequestId: string;
  text: string;
  preferredDeviceId: string | null;
  attachmentIds?: string[];
};

/** Binds typed and voice turns to the same persisted conversation. */
export class MobileConversationController {
  private conversationValue: MobileConversation | undefined;
  private typedTurnsInFlight = 0;

  public constructor(
    private readonly backend: MobileConversationBackend,
    private readonly idempotencyKey: () => string
  ) {}

  public get conversationId(): string | undefined {
    return this.conversationValue?.id;
  }

  /**
   * Whether a pushed reply update should re-read the open conversation. This device's own typed turn is read when
   * its request settles instead; reading earlier would show the message while it is still pending in the input box.
   */
  public shouldRefreshOn(update: { conversationId: string; voiceTurn: boolean }): boolean {
    return update.conversationId === this.conversationValue?.id && (update.voiceTurn || this.typedTurnsInFlight === 0);
  }

  public async open(conversationId?: string, title?: string | null): Promise<MobileConversation> {
    this.conversationValue = conversationId
      ? await this.backend.getConversation(conversationId)
      : await this.backend.createConversation(title);
    return this.conversationValue;
  }

  public async sendTyped(
    text: string,
    preferredDeviceId?: string,
    attachmentIds?: readonly string[]
  ): Promise<{ assistantText: string }> {
    const conversationId = this.conversationValue?.id;
    const rawNormalized = text.trim();
    const cleanedAttachmentIds = (attachmentIds ?? []).filter(id => typeof id === "string" && id.trim().length > 0);
    const normalized = rawNormalized || (cleanedAttachmentIds.length > 0 ? "请分析这个附件，说明关键信息并给出处理建议。" : "");
    const key = this.idempotencyKey().trim();
    if (!conversationId) {
      throw new Error("A mobile conversation must be open before sending text.");
    }
    if (!normalized) {
      throw new Error("Typed message text is required.");
    }
    if (!key || key.length > 200) {
      throw new Error("A bounded typed-message idempotency key is required.");
    }

    this.typedTurnsInFlight++;
    try {
      return await this.backend.sendTextTurn(
        conversationId,
        {
          clientRequestId: key,
          text: normalized,
          preferredDeviceId: preferredDeviceId ?? null,
          ...(cleanedAttachmentIds.length > 0 ? { attachmentIds: cleanedAttachmentIds } : {})
        },
        key);
    } finally {
      this.typedTurnsInFlight--;
    }
  }
}
