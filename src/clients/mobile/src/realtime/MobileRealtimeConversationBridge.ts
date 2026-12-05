import type { RealtimeSession } from "@openai/agents-realtime";
import { VoiceAgentSession, type VoiceTurnBackend } from "@jarvis/realtime-agent";
import { createMobileUuid } from "../platform/mobileUuid";

export interface MobileRealtimePersistenceBackend {
  voiceTurns: VoiceTurnBackend;
  markConnected(input: { sessionId: string; externalSessionId: string; idempotencyKey: string }): Promise<unknown>;
  markEnded(input: { sessionId: string; reason: string; status: "rotated" | "disconnected" | "failed"; idempotencyKey: string }): Promise<unknown>;
}

export class MobileRealtimeConversationBridge {
  private session?: RealtimeSession;
  private closed = false;
  private turns?: VoiceAgentSession;
  private readonly onEvent = (event: Parameters<VoiceAgentSession["onPlaybackEvent"]>[0] & {
    item_id?: string; transcript?: string
  }): void => {
    this.turns?.onPlaybackEvent(event);
    if (event.type === "conversation.item.input_audio_transcription.completed"
      && typeof event.item_id === "string" && typeof event.transcript === "string") {
      this.turns?.onTranscript(event.item_id, event.transcript);
    }
  };

  constructor(
    private readonly realtimeSessionId: string,
    private readonly backend: MobileRealtimePersistenceBackend,
    private readonly idempotencyKey: () => string = () => `mobile-realtime-${createMobileUuid()}`,
    private readonly externalSessionId: string = createMobileUuid()
  ) {}

  public async connect(session: RealtimeSession): Promise<void> {
    if (this.closed) throw new Error("A closed mobile realtime bridge cannot reconnect.");
    if (this.session) return;
    await this.backend.markConnected({
      sessionId: this.realtimeSessionId, externalSessionId: this.externalSessionId, idempotencyKey: this.idempotencyKey()
    });
    if (this.closed) {
      session.close();
      throw new Error("A mobile realtime bridge was closed during connection setup.");
    }
    this.session = session;
    this.turns = new VoiceAgentSession(this.realtimeSessionId, this.backend.voiceTurns,
      event => session.transport.sendEvent(event), () => this.session === session && !this.closed);
    session.transport.on("*", this.onEvent);
  }

  public async close(reason = "mobile-disconnected", status: "rotated" | "disconnected" | "failed" = "disconnected"): Promise<void> {
    if (this.closed) return;
    this.closed = true;
    this.session?.transport.off("*", this.onEvent);
    this.session?.close();
    this.session = undefined;
    await this.backend.markEnded({ sessionId: this.realtimeSessionId, reason, status, idempotencyKey: this.idempotencyKey() });
  }
}
