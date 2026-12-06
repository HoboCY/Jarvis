import {
  RealtimeSession,
  type RealtimeSessionOptions,
  REALTIME_ROTATION_AFTER_MS,
  SessionRotationStateMachine,
  createRealtimeAgent,
  createVoicePlaybackAgent,
  voiceInputConfig,
  VoiceAgentSession,
  type VoiceTurnBackend,
  mapRealtimeConnectionError,
  sendTypedMessage,
  type RealtimeTaskBackend,
  type NormalizedRealtimeEvent
} from "@jarvis/realtime-agent";
import {
  OpenAIRealtimeWebRTC,
  type RealtimeTransportLayer
} from "@openai/agents-realtime";
import type { WakeWordDetector } from "./wake-word.js";
import { wakeAcknowledgementText } from "./wake-acknowledgement.js";
import { classifyDelegateResponse, projectPhase9bRealtimeConnection, type DelegateObservation } from "./phase9b-realtime-observation.js";

export interface DesktopRealtimeBackend {
  voiceTurns?: VoiceTurnBackend;
  markConnected: (input: {
    sessionId: string;
    externalSessionId: string;
    idempotencyKey: string;
  }) => Promise<unknown>;
  markEnded: (input: {
    sessionId: string;
    reason: string;
    status: "rotated" | "disconnected" | "failed";
    idempotencyKey: string;
  }) => Promise<unknown>;
  ingest: (input: {
    conversationId: string;
    events: NormalizedRealtimeEvent[];
    idempotencyKey: string;
  }) => Promise<unknown>;
  delegateTask?: RealtimeTaskBackend["delegateTask"];
  getTaskStatus?: RealtimeTaskBackend["getTaskStatus"];
  cancelTask?: RealtimeTaskBackend["cancelTask"];
  rememberFact?: RealtimeTaskBackend["rememberFact"];
}

export type RealtimeTaskStatusResponse = {
  taskId: string;
  status: string;
  progressSummary: string | null;
  requiresUserAction: boolean;
};

export type RealtimeCancelResponse = {
  accepted: boolean;
  status: string;
};

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;

function responseRecord(value: unknown, message: string): Record<string, unknown> {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    throw new Error(message);
  }
  return value as Record<string, unknown>;
}

function responseString(value: unknown, message: string, maxLength = 200): string {
  if (typeof value !== "string" || value.trim().length === 0 || value.length > maxLength) {
    throw new Error(message);
  }
  return value.trim();
}

function responseStatus(value: unknown, message: string): string {
  return responseString(value, message, 100);
}

function realtimeResponseId(value: unknown): string | undefined {
  if (typeof value !== "string") {
    return undefined;
  }
  const responseId = value.trim();
  return responseId.length > 0 && responseId.length <= 200 ? responseId : undefined;
}

function responseIdFromTurnStarted(event: unknown): string | undefined {
  if (typeof event !== "object" || event === null) {
    return undefined;
  }
  const providerData = (event as { providerData?: unknown }).providerData;
  if (typeof providerData !== "object" || providerData === null) {
    return undefined;
  }
  const response = (providerData as { response?: unknown }).response;
  if (typeof response !== "object" || response === null) {
    return undefined;
  }
  return realtimeResponseId((response as { id?: unknown }).id);
}

function responseIdFromDelta(event: unknown): string | undefined {
  if (typeof event !== "object" || event === null) {
    return undefined;
  }
  return realtimeResponseId((event as { responseId?: unknown }).responseId);
}

function responseIdFromTurnDone(event: unknown): string | undefined {
  if (typeof event !== "object" || event === null) {
    return undefined;
  }
  const response = (event as { response?: unknown }).response;
  if (typeof response !== "object" || response === null) {
    return undefined;
  }
  return realtimeResponseId((response as { id?: unknown }).id);
}

export function mapRealtimeTaskStatusResponse(value: unknown): RealtimeTaskStatusResponse {
  const message = "Invalid Realtime task status response.";
  const item = responseRecord(value, message);
  const rawTaskId = item.taskId ?? item.id;
  if (typeof rawTaskId !== "string" || !uuidPattern.test(rawTaskId)) {
    throw new Error(message);
  }

  const status = responseStatus(item.status, message);
  const progressSummary = item.progressSummary;
  if (progressSummary !== undefined
    && progressSummary !== null
    && (typeof progressSummary !== "string" || progressSummary.length > 2_000)) {
    throw new Error(message);
  }

  const normalizedStatus = status.toLowerCase();
  return {
    taskId: rawTaskId,
    status,
    progressSummary: progressSummary === undefined || progressSummary === null ? null : progressSummary,
    requiresUserAction: normalizedStatus === "waitingforapproval"
      || normalizedStatus === "waitingforuserinput"
  };
}

export function mapRealtimeCancelResponse(value: unknown): RealtimeCancelResponse {
  const message = "Invalid Realtime cancellation response.";
  const item = responseRecord(value, message);
  if (typeof item.accepted !== "boolean") {
    throw new Error(message);
  }

  return {
    accepted: item.accepted,
    status: responseStatus(item.status, message)
  };
}

export type DesktopRealtimeStatus = "disconnected" | "connecting" | "connected" | "degraded";

export type DesktopRealtimeWakeState = "standby" | "awake" | "error";

export type DesktopRealtimeWakeAcknowledgementPlayer = {
  play: () => Promise<void>;
  cancel?: () => void;
};

export type DesktopRealtimePersistenceRetryReason = "event-ingest" | "session-end";

export type DesktopRealtimeConnectionInput = {
  realtimeSessionId: string;
  clientSecret: string;
  webRtcUrl?: string;
  model: string;
  voice: string;
  instructions: string;
  mediaStream?: MediaStream;
};

export type DesktopRealtimeSessionFactory = (
  agent: ReturnType<typeof createRealtimeAgent>,
  options: Partial<RealtimeSessionOptions>
) => RealtimeSession;

export type DesktopRealtimeTransportFactory = (mediaStream: MediaStream) => RealtimeTransportLayer;

export type DesktopRealtimeConnectionObservation = {
  remoteAudioTrackCount: number;
  liveRemoteAudioTrackCount: number;
};

type PreparedRealtimeSession = {
  session: RealtimeSession;
  sessionId: string;
  externalSessionId: string;
  generation: number;
};

type PendingRealtimeBatch = {
  events: NormalizedRealtimeEvent[];
  idempotencyKey: string;
};

type PendingSessionEnd = {
  sessionId: string;
  reason: string;
  status: "rotated" | "disconnected" | "failed";
  idempotencyKey: string;
};

type PendingSessionEndOperation = {
  pendingEnd: PendingSessionEnd;
  promise: Promise<void>;
};

type ConfirmedRealtimeSession = PreparedRealtimeSession;

const actualSessionIdTimeoutMs = 500;
const wakeAcknowledgementEchoWindowMs = 1_500;
const wakeAcknowledgementEchoPattern = /^[\s\p{P}\p{S}]*(?:我在|在)[\s\p{P}\p{S}]*$/u;
const realtimeWakeAcknowledgementTimeoutMs = 3_000;
const realtimeWakeAcknowledgementPostSpeechDelayMs = 250;

function errorEventId(error: unknown): string | undefined {
  if (typeof error !== "object" || error === null) {
    return undefined;
  }
  const direct = (error as { event_id?: unknown }).event_id;
  if (typeof direct === "string" && direct) {
    return direct;
  }
  const nested = (error as { error?: unknown }).error;
  if (typeof nested === "object" && nested !== null) {
    const nestedId = (nested as { event_id?: unknown }).event_id;
    if (typeof nestedId === "string" && nestedId) {
      return nestedId;
    }
  }
  return undefined;
}

export class DesktopRealtimeController {
  private session: RealtimeSession | undefined;
  private voiceTurns?: VoiceAgentSession;
  private sessionId: string | undefined;
  private externalSessionId: string | undefined;
  private readonly rotation: SessionRotationStateMachine;
  private readonly delegateObservation: DelegateObservation = {
    delegateToolAdvertised: "unavailable", delegateTextResponseCount: 0, delegateToolResponseCount: 0, delegateSdkCallCount: 0
  };
  private readonly textByItem = new Map<string, string>();
  private readonly modalityByItem = new Map<string, "text" | "audioWithTranscript">();
  private readonly pendingBatches: PendingRealtimeBatch[] = [];
  private eventIngestPersistenceFailed = false;
  private readonly pendingSessionEnds = new Map<string, PendingSessionEnd>();
  private readonly pendingSessionEndOperations = new Map<string, PendingSessionEndOperation>();
  private readonly confirmedSessions = new Map<string, ConfirmedRealtimeSession>();
  private readonly terminalizedSessionIds = new Set<string>();
  private disconnectOperation: Promise<boolean> | undefined;
  private persistenceTimer: ReturnType<typeof setTimeout> | undefined;
  private persistenceFlush: Promise<boolean> | undefined;
  private rotationTimer: ReturnType<typeof setInterval> | undefined;
  private rotationOperation: Promise<void> | undefined;
  private statusValue: DesktopRealtimeStatus = "disconnected";
  private connectionGeneration = 0;
  private nextConnectionGeneration = 0;
  private lifecycleGeneration = 0;
  private readonly pendingAudioInterruptions = new WeakSet<RealtimeSession>();
  private readonly interruptedItems = new WeakMap<RealtimeSession, Set<string>>();
  private wakeWordDetector: WakeWordDetector | undefined;
  private removeWakeWordDetection: (() => void) | undefined;
  private removeWakeWordState: (() => void) | undefined;
  private wakeWordStarted = false;
  private wakeStateValue: DesktopRealtimeWakeState = "standby";
  private activeWakeResponseId: string | undefined;
  private wakeAcknowledgementPlayer: DesktopRealtimeWakeAcknowledgementPlayer | undefined;
  private wakeAcknowledgementGeneration = 0;
  private pendingWakeAcknowledgementGeneration: number | undefined;
  private activeWakeAcknowledgementEventId: string | undefined;
  private onRealtimeWakeAckEvent: ((event: Record<string, unknown>) => void) | undefined;
  private activeSpeechItemId: string | undefined;
  private userSpeaking = false;
  private pendingMuteAfterSpeech = false;
  private wakeOpenedAtMs: number | undefined;
  private readonly speechStartedAtByItem = new Map<string, number>();
  private rotationPlaybackPaused = false;
  private realtimeMediaStream: MediaStream | undefined;
  private onWakeStateChange: ((state: DesktopRealtimeWakeState) => void) | undefined;
  private rotationProvider: (() => Promise<{
    realtimeSessionId: string;
    clientSecret: string;
    webRtcUrl?: string;
    model: string;
    voice: string;
    instructions: string;
  }>) | undefined;
  private lifecycleFrozen = false;

  public constructor(
    private readonly conversationId: string,
    private readonly backend: DesktopRealtimeBackend,
    private readonly onStatus: (status: DesktopRealtimeStatus, error?: string) => void,
    private readonly now: () => number = () => Date.now(),
    private readonly createSession: DesktopRealtimeSessionFactory = (agent, options) => new RealtimeSession(agent, options),
    private readonly createTransport: DesktopRealtimeTransportFactory = mediaStream =>
      new OpenAIRealtimeWebRTC({ mediaStream }),
    rotationAfterMs = REALTIME_ROTATION_AFTER_MS,
    private readonly onConnectionObservation?: (observation: DesktopRealtimeConnectionObservation) => void,
    private readonly onDelegateObservation?: (observation: DelegateObservation) => void
  ) {
    const isLiveOverride = rotationAfterMs !== REALTIME_ROTATION_AFTER_MS;
    if (!Number.isSafeInteger(rotationAfterMs)
      || rotationAfterMs <= 0
      || isLiveOverride && (rotationAfterMs < 20 * 1000 || rotationAfterMs > 120 * 1000)) {
      throw new RangeError("Realtime rotation interval is invalid.");
    }
    this.rotation = new SessionRotationStateMachine(rotationAfterMs);
  }

  public get status(): DesktopRealtimeStatus {
    return this.statusValue;
  }

  public get realtimeSessionId(): string | undefined {
    return this.sessionId;
  }

  public get activeConversationId(): string {
    return this.conversationId;
  }

  public get wakeState(): DesktopRealtimeWakeState {
    return this.wakeStateValue;
  }

  public setWakeAcknowledgementPlayer(
    player?: DesktopRealtimeWakeAcknowledgementPlayer
  ): void {
    this.wakeAcknowledgementPlayer = player;
  }

  public createRealtimeWakeAcknowledgementPlayer(
    options: { timeoutMs?: number; postSpeechDelayMs?: number } = {}
  ): DesktopRealtimeWakeAcknowledgementPlayer {
    const timeoutMs = options.timeoutMs ?? realtimeWakeAcknowledgementTimeoutMs;
    const postSpeechDelayMs = options.postSpeechDelayMs ?? realtimeWakeAcknowledgementPostSpeechDelayMs;
    let cancelActive: (() => void) | undefined;

    return {
      play: () => {
        const session = this.session;
        if (!session || this.statusValue !== "connected") {
          return Promise.resolve();
        }
        if (this.voiceTurns?.isSpeaking) {
          try {
            session.interrupt();
          } catch {
            // A failed pre-interrupt must not strand the wake acknowledgement.
          }
        }

        const key = `jarvis-wake-ack-${crypto.randomUUID()}`;
        this.activeWakeAcknowledgementEventId = key;

        return new Promise<void>(resolve => {
          let settled = false;
          let responseId: string | undefined;
          let postSpeechTimer: ReturnType<typeof setTimeout> | undefined;

          const finish = (): void => {
            if (settled) {
              return;
            }
            settled = true;
            cancelActive = undefined;
            clearTimeout(timeout);
            if (postSpeechTimer !== undefined) {
              clearTimeout(postSpeechTimer);
              postSpeechTimer = undefined;
            }
            if (this.activeWakeAcknowledgementEventId === key) {
              this.activeWakeAcknowledgementEventId = undefined;
            }
            if (this.onRealtimeWakeAckEvent === onEvent) {
              this.onRealtimeWakeAckEvent = undefined;
            }
            resolve();
          };

          const schedulePostSpeechFinish = (): void => {
            clearTimeout(timeout);
            if (postSpeechDelayMs > 0) {
              postSpeechTimer ??= setTimeout(finish, postSpeechDelayMs);
            } else {
              finish();
            }
          };

          const onEvent = (event: Record<string, unknown>): void => {
            if (event.type === "error" && errorEventId(event.error) === key) {
              finish();
              return;
            }
            const response = typeof event.response === "object" && event.response !== null
              ? (event.response as { id?: unknown; status?: unknown; metadata?: Record<string, unknown> | null })
              : undefined;
            if (event.type === "response.created" && response?.metadata?.jarvis_wake_ack === key && typeof response.id === "string") {
              responseId = response.id;
            }
            const stopped = event.type === "output_audio_buffer.stopped" || event.type === "output_audio_buffer.cleared";
            const id = typeof response?.id === "string"
              ? response.id
              : typeof event.response_id === "string"
                ? event.response_id
                : undefined;
            if (!responseId || (id ? id !== responseId : !stopped)) {
              return;
            }
            if (stopped) {
              schedulePostSpeechFinish();
            } else if (event.type === "response.done" && response?.status !== "completed") {
              finish();
            }
          };

          const timeout = setTimeout(() => {
            finish();
          }, Math.max(1, timeoutMs));

          cancelActive = () => {
            if (!settled && responseId && this.session === session) {
              try {
                session.interrupt();
              } catch {
                // A failed cancellation must not strand the wake turn.
              }
            }
            finish();
          };

          this.onRealtimeWakeAckEvent = onEvent;
          try {
            session.transport.sendEvent({
              type: "response.create",
              event_id: key,
              response: {
                conversation: "none",
                output_modalities: ["audio"],
                tools: [],
                tool_choice: "none",
                metadata: { jarvis_wake_ack: key },
                instructions: `逐字朗读输入文本。只读出“${wakeAcknowledgementText}”，不要添加任何其他内容。`,
                input: [{ type: "message", role: "user", content: [{ type: "input_text", text: wakeAcknowledgementText }] }]
              }
            });
          } catch {
            finish();
          }
        });
      },
      cancel: () => {
        cancelActive?.();
      }
    };
  }

  public get persistenceRetryReason(): DesktopRealtimePersistenceRetryReason | undefined {
    if (this.eventIngestPersistenceFailed) {
      return "event-ingest";
    }
    return this.pendingSessionEnds.size > 0
      ? "session-end"
      : undefined;
  }

  public setWakeWordDetector(
    detector: WakeWordDetector,
    onWakeStateChange?: (state: DesktopRealtimeWakeState) => void
  ): void {
    this.removeWakeWordDetection?.();
    this.removeWakeWordState?.();
    this.wakeWordDetector = detector;
    this.removeWakeWordDetection = detector.onDetected(() => this.wake());
    this.removeWakeWordState = detector.onStateChange(state => {
      if (state === "error") {
        // The Main process has already stopped the native detector before
        // publishing this state. Mark the local lifecycle as restartable
        // without allowing audio to remain open during the retry.
        this.wakeWordStarted = false;
        this.failClosedAudio(this.session, "error");
        this.onStatus(this.statusValue, "本地中文唤醒词检测不可用，请检查模型文件和麦克风权限。");
      }
    });
    this.onWakeStateChange = onWakeStateChange;
    onWakeStateChange?.(this.wakeStateValue);
  }

  public setRotationProvider(
    provider: () => Promise<{
      realtimeSessionId: string;
      clientSecret: string;
      webRtcUrl?: string;
      model: string;
      voice: string;
      instructions: string;
    }>
  ): void {
    this.rotationProvider = provider;
  }

  /**
   * Freeze all new connection and rotation work before the Main process asks
   * the renderer to flush and acknowledge desktop shutdown.
   */
  public freezeForShutdown(): void {
    this.lifecycleGeneration++;
    this.lifecycleFrozen = true;
    this.stopRotationTimer();
    this.failClosedAudio(this.session);
  }

  public async connect(input: DesktopRealtimeConnectionInput): Promise<void> {
    if (this.lifecycleFrozen) {
      throw new Error("Realtime shutdown is already in progress.");
    }
    const lifecycleGeneration = this.lifecycleGeneration;
    if (!input.clientSecret || !input.realtimeSessionId || !input.instructions.trim()) {
      throw new Error("A realtime session id, instructions, and ephemeral client secret are required.");
    }
    if (input.mediaStream && !this.wakeWordDetector) {
      throw new Error("A local wake word detector is required before opening the realtime microphone.");
    }

    if (input.mediaStream) {
      this.realtimeMediaStream = input.mediaStream;
    }

    const previousSession = this.session;
    const previousSessionId = this.sessionId;
    const previousStatus = this.statusValue;
    this.statusValue = "connecting";
    this.onStatus(this.statusValue);

    try {
      const prepared = await this.prepareSession(input, lifecycleGeneration);
      if (this.lifecycleFrozen || lifecycleGeneration !== this.lifecycleGeneration) {
        prepared.session.close();
        throw new Error("Realtime shutdown is already in progress.");
      }
      this.activate(prepared);
    } catch (error) {
      const mapped = mapRealtimeConnectionError(error);
      if (lifecycleGeneration !== this.lifecycleGeneration) {
        await this.releaseAudioResources();
        throw error;
      }
      if (previousSession && previousSessionId) {
        // prepareSession never mutates the active connection, so this is a
        // true state-preserving failure path rather than a restore-after-swap.
        this.statusValue = previousStatus;
        if (previousStatus === "connected") {
          this.startRotationTimer();
        }
      } else {
        this.stopRotationTimer();
        this.session = undefined;
        this.sessionId = undefined;
        this.externalSessionId = undefined;
        this.rotation.disconnected();
        this.statusValue = "degraded";
        await this.releaseAudioResources();
      }
      this.onStatus(this.statusValue, mapped.message);
      throw error;
    }
  }

  private async prepareSession(
    input: DesktopRealtimeConnectionInput,
    expectedLifecycleGeneration = this.lifecycleGeneration
  ): Promise<PreparedRealtimeSession> {
    if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
      throw new Error("Realtime shutdown is already in progress.");
    }
    const generation = ++this.nextConnectionGeneration;
    const mediaStream = input.mediaStream ?? this.realtimeMediaStream;
    if (mediaStream) {
      this.setMediaStreamEnabled(mediaStream, false);
    }
    const taskBackend = this.backend.delegateTask
      && this.backend.getTaskStatus
      && this.backend.cancelTask
      && this.backend.rememberFact
      ? {
          delegateTask: this.backend.delegateTask,
          getTaskStatus: this.backend.getTaskStatus,
          cancelTask: this.backend.cancelTask,
          rememberFact: this.backend.rememberFact
        }
      : undefined;
    const agent = this.backend.voiceTurns && !this.onDelegateObservation
      ? createVoicePlaybackAgent(input.voice)
      : createRealtimeAgent(input.instructions, input.voice, { backend: taskBackend, sessionScope: input.realtimeSessionId });
    const session = this.createSession(agent, {
      transport: mediaStream ? this.createTransport(mediaStream) : "webrtc",
      model: input.model,
      historyStoreAudio: false,
      tracingDisabled: true,
      config: {
        audio: {
          input: voiceInputConfig,
          output: { voice: input.voice }
        }
      }
    });
    this.bindTransport(session, generation, input.realtimeSessionId);
    const actualSessionId = new Promise<string>(resolve => {
      session.transport.on("*", event => {
        if (event.type !== "session.created" || typeof event.session?.id !== "string") {
          return;
        }

        const value = event.session.id.trim();
        if (value) {
          resolve(value);
        }
      });
    });

    try {
      await session.connect({
        apiKey: input.clientSecret,
        model: input.model,
        ...(input.webRtcUrl ? { url: input.webRtcUrl } : {})
      });
      if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
        throw new Error("Realtime shutdown is already in progress.");
      }
      if (session.transport instanceof OpenAIRealtimeWebRTC) {
        const observation = projectPhase9bRealtimeConnection(
          input.realtimeSessionId, session.transport.connectionState.peerConnection);
        if (observation !== undefined) {
          this.onConnectionObservation?.({
            remoteAudioTrackCount: observation.remoteAudioTrackCount,
            liveRemoteAudioTrackCount: observation.liveRemoteAudioTrackCount
          });
          if (typeof window !== "undefined" && window.jarvisPhase9b !== undefined) {
            await window.jarvisPhase9b.observeRealtimeConnection(observation);
          }
        }
      }
      if (mediaStream) {
        session.mute(true);
      }
      let timeout: ReturnType<typeof setTimeout> | undefined;
      let actualExternalSessionId: string;
      try {
        actualExternalSessionId = await Promise.race([
          actualSessionId,
          new Promise<never>((_, reject) => {
            timeout = setTimeout(
              () => reject(new Error("Realtime connection did not provide the actual WebRTC session id.")),
              actualSessionIdTimeoutMs);
          })
        ]);
      } finally {
        if (timeout) {
          clearTimeout(timeout);
        }
      }
      if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
        throw new Error("Realtime shutdown is already in progress.");
      }
      await this.backend.markConnected({
        sessionId: input.realtimeSessionId,
        externalSessionId: actualExternalSessionId,
        idempotencyKey: crypto.randomUUID()
      });
      this.terminalizedSessionIds.delete(input.realtimeSessionId);
      this.confirmedSessions.set(input.realtimeSessionId, {
        session,
        sessionId: input.realtimeSessionId,
        externalSessionId: actualExternalSessionId,
        generation
      });
      if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
        throw new Error("Realtime shutdown is already in progress.");
      }
      await this.startWakeWordDetector();
      if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
        throw new Error("Realtime shutdown is already in progress.");
      }
      return {
        session,
        sessionId: input.realtimeSessionId,
        externalSessionId: actualExternalSessionId,
        generation
      };
    } catch (error) {
      session.close();
      // Main owns the terminal transition once shutdown has frozen the
      // lifecycle. Retrying here would send a second ended request with a
      // different idempotency key after Main compensation has completed.
      if (!this.lifecycleFrozen) {
        await this.markFailed(input.realtimeSessionId, "connection-failed");
      }
      throw error;
    }
  }

  private activate(prepared: PreparedRealtimeSession): void {
    // The generation is switched before the object references so stale old
    // transport callbacks are rejected during the tiny swap window.
    this.connectionGeneration = prepared.generation;
    this.session = prepared.session;
    this.sessionId = prepared.sessionId;
    this.externalSessionId = prepared.externalSessionId;
    this.activeWakeResponseId = undefined;
    this.activeWakeAcknowledgementEventId = undefined;
    this.onRealtimeWakeAckEvent = undefined;
    this.activeSpeechItemId = undefined;
    this.userSpeaking = false;
    this.pendingMuteAfterSpeech = false;
    this.wakeOpenedAtMs = undefined;
    this.speechStartedAtByItem.clear();
    this.textByItem.clear();
    this.modalityByItem.clear();
    this.rotation.connected(this.now());
    this.setWakeState("standby");
    this.syncVoicePlaybackPaused();
    if (this.realtimeMediaStream) {
      this.setMediaStreamEnabled(this.realtimeMediaStream, false);
      prepared.session.mute(true);
    }
    this.statusValue = "connected";
    this.onStatus(this.statusValue);
    this.startRotationTimer();
  }

  public async sendTyped(text: string, persist: (text: string) => Promise<unknown>): Promise<void> {
    if (!this.session || !this.sessionId) {
      throw new Error("Realtime is not connected.");
    }

    await sendTypedMessage(this.session, text, persist);
    this.rotation.activity(this.now());
  }

  public async flushPendingPersistence(): Promise<boolean> {
    while (true) {
      if (this.persistenceTimer) {
        clearTimeout(this.persistenceTimer);
        this.persistenceTimer = undefined;
      }

      const inFlight = this.persistenceFlush;
      if (inFlight) {
        if (!await inFlight) {
          return false;
        }
      } else {
        const flush = this.flushBatches();
        this.persistenceFlush = flush;
        try {
          if (!await flush) {
            return false;
          }
        } finally {
          if (this.persistenceFlush === flush) {
            this.persistenceFlush = undefined;
          }
        }
      }

      // A transport callback can enqueue another batch while the previous
      // request is resolving. Never let rotation observe a false-empty queue.
      await Promise.resolve();
      if (this.pendingBatches.length === 0) {
        return true;
      }
    }
  }

  public async retryPersistence(): Promise<boolean> {
    if (!await this.flushPendingPersistence() || !await this.retryPendingSessionEnd()) {
      return false;
    }

    if (this.statusValue === "degraded") {
      this.statusValue = this.session ? "connected" : "disconnected";
      this.onStatus(this.statusValue);
      if (this.session && !this.lifecycleFrozen) {
        this.startRotationTimer();
      }
    }

    return true;
  }

  public setMicrophoneMuted(muted: boolean): void {
    if (!this.realtimeMediaStream) {
      this.session?.mute(muted);
      if (muted) {
        this.setWakeState("standby");
      }
      return;
    }

    if (muted) {
      this.pendingMuteAfterSpeech = false;
      this.wakeOpenedAtMs = undefined;
      this.setWakeState("standby");
      this.syncVoicePlaybackPaused();
      this.setMediaStreamEnabled(this.realtimeMediaStream, false);
      this.session?.mute(true);
      return;
    }

    if (this.wakeStateValue === "awake") {
      this.setMediaStreamEnabled(this.realtimeMediaStream, true);
      this.session?.mute(false);
    }
  }

  public wake(): void {
    if (this.statusValue !== "connected" || !this.session) {
      return;
    }
    if (this.wakeStateValue !== "standby" || this.pendingWakeAcknowledgementGeneration !== undefined) {
      return;
    }

    const session = this.session;
    const sessionId = this.sessionId;
    if (!sessionId) {
      return;
    }

    const generation = this.connectionGeneration;
    const acknowledgementGeneration = ++this.wakeAcknowledgementGeneration;
    this.pendingWakeAcknowledgementGeneration = acknowledgementGeneration;
    this.pendingMuteAfterSpeech = false;
    this.syncVoicePlaybackPaused();
    this.setMediaStreamEnabled(this.realtimeMediaStream, false);
    session.mute(true);

    const player = this.wakeAcknowledgementPlayer;
    if (!player) {
      this.finishWakeAcknowledgement(session, generation, sessionId, acknowledgementGeneration);
      return;
    }

    let playback: Promise<void>;
    try {
      playback = player.play();
    } catch {
      this.finishWakeAcknowledgement(session, generation, sessionId, acknowledgementGeneration);
      return;
    }
    void Promise.resolve(playback)
      .catch(() => undefined)
      .then(() => {
        this.finishWakeAcknowledgement(session, generation, sessionId, acknowledgementGeneration);
      });
  }

  public async retryWakeWord(): Promise<void> {
    if (this.statusValue !== "connected" || !this.session) {
      throw new Error("Realtime is not connected.");
    }
    if (!this.wakeWordDetector) {
      throw new Error("Local wake-word detector is not configured.");
    }
    if (this.wakeWordStarted && this.wakeStateValue !== "error") {
      return;
    }

    this.failClosedAudio(this.session, "error");
    try {
      await this.startWakeWordDetector();
      this.setWakeState("standby");
    } catch {
      this.failClosedAudio(this.session, "error");
      const message = "本地中文唤醒词检测不可用，请检查模型文件和麦克风权限后重试。";
      this.onStatus(this.statusValue, message);
      throw new Error(message);
    }
  }

  public interrupt(): void {
    const session = this.session;
    this.failClosedAudio(session);
    session?.interrupt();
  }

  public async disconnect(reason = "user-disconnected"): Promise<boolean> {
    const inFlight = this.disconnectOperation;
    if (inFlight) {
      return await inFlight;
    }

    const operation = this.performDisconnect(reason);
    this.disconnectOperation = operation;
    try {
      return await operation;
    } finally {
      if (this.disconnectOperation === operation) {
        this.disconnectOperation = undefined;
      }
    }
  }

  private async performDisconnect(reason: string): Promise<boolean> {
    this.lifecycleGeneration++;
    this.voiceTurns = undefined;
    this.stopRotationTimer();
    this.failClosedAudio(this.session);
    if (!await this.flushPendingPersistence()) {
      this.statusValue = "degraded";
      this.onStatus(
        this.statusValue,
        this.session
          ? "Message persistence failed; the realtime session remains connected for retry."
          : "Message persistence failed; retry is required before the session can finish disconnecting."
      );
      if (this.session && !this.lifecycleFrozen) {
        this.startRotationTimer();
      }
      return false;
    }

    const pendingSessionIdsBeforeRetry = new Set(this.pendingSessionEnds.keys());
    const pendingSessionEndsSucceeded = await this.retryPendingSessionEnd();

    this.connectionGeneration = ++this.nextConnectionGeneration;
    const session = this.session;
    const sessionId = this.sessionId;
    const confirmedSessions = new Map(this.confirmedSessions);
    if (session && sessionId && !confirmedSessions.has(sessionId)) {
      confirmedSessions.set(sessionId, {
        session,
        sessionId,
        externalSessionId: this.externalSessionId ?? "",
        generation: this.connectionGeneration
      });
    }
    this.session = undefined;
    this.sessionId = undefined;
    this.externalSessionId = undefined;
    this.rotation.disconnected();
    const closedSessions = new Set<RealtimeSession>();
    for (const confirmed of confirmedSessions.values()) {
      confirmed.session.close();
      closedSessions.add(confirmed.session);
    }
    if (session && !closedSessions.has(session)) {
      session.close();
    }
    await this.releaseAudioResources();
    let terminalFailure = false;
    for (const confirmed of confirmedSessions.values()) {
      if (this.terminalizedSessionIds.has(confirmed.sessionId)) {
        continue;
      }
      if (pendingSessionIdsBeforeRetry.has(confirmed.sessionId)
        && this.pendingSessionEnds.has(confirmed.sessionId)) {
        terminalFailure = true;
        continue;
      }
      const pendingEnd = this.pendingSessionEnds.get(confirmed.sessionId) ?? {
          sessionId: confirmed.sessionId,
          reason,
          status: "disconnected",
          idempotencyKey: crypto.randomUUID()
        } satisfies PendingSessionEnd;
      try {
        await this.persistSessionEnd(pendingEnd);
      } catch (error) {
        this.statusValue = "degraded";
        this.onStatus(this.statusValue, mapRealtimeConnectionError(error).message);
        terminalFailure = true;
      }
    }
    if (terminalFailure || !pendingSessionEndsSucceeded) {
      return false;
    }
    this.statusValue = "disconnected";
    this.onStatus(this.statusValue);
    return true;
  }

  private bindTransport(session: RealtimeSession, generation: number, boundSessionId: string): void {
    const isCurrent = (): boolean => this.isCurrent(session, generation, boundSessionId);
    // Keep delegated work bound to this conversation during an automatic WebRTC rotation.
    const turns: VoiceAgentSession | undefined = this.backend.voiceTurns && (this.voiceTurns ??= new VoiceAgentSession(boundSessionId,
      this.backend.voiceTurns, event => this.session!.transport.sendEvent(event),
      () => !!this.session && this.voiceTurns === turns && !this.lifecycleFrozen));
    const playbackOnly = (): boolean => !!turns && (!this.onDelegateObservation || turns.busy);
    const observeDelegate = this.onDelegateObservation;
    if (observeDelegate) {
      // The acknowledgment can arrive during connect. Keep it local to its transport until a response completes.
      let advertised: DelegateObservation["delegateToolAdvertised"] = "unavailable";
      const counts = this.delegateObservation;
      session.transport.on("*", event => {
        if (event.type === "session.created" || event.type === "session.updated") {
          const tools = event.session?.tools;
          advertised = Array.isArray(tools)
            ? tools.some(tool => tool?.type === "function" && tool.name === "delegate_task") ? 1 : 0
            : "unavailable";
        }
        if (!isCurrent() || event.type !== "response.done" || event.response?.status !== "completed") return;
        const kind = classifyDelegateResponse(event.response.output);
        if (kind === undefined) return;
        const key = kind === "delegate" ? "delegateToolResponseCount" : "delegateTextResponseCount";
        counts[key] = Math.min(128, counts[key] + 1);
        counts.delegateToolAdvertised = advertised;
        observeDelegate({ ...counts });
      });
      session.transport.on("function_call", event => {
        if (!isCurrent() || event.name !== "delegate_task") return;
        counts.delegateSdkCallCount = Math.min(128, counts.delegateSdkCallCount + 1);
        observeDelegate({ ...counts });
      });
    }
    session.transport.on("turn_started", event => {
      if (!isCurrent() || this.wakeStateValue !== "awake") {
        return;
      }
      this.activeWakeResponseId = responseIdFromTurnStarted(event);
    });
    session.transport.on("connection_change", status => {
      if (isCurrent() && status === "disconnected" && this.statusValue === "connected") {
        this.failClosedAudio(session);
        const droppedSessionId = boundSessionId;
        this.voiceTurns = undefined;
        this.session = undefined;
        this.sessionId = undefined;
        this.externalSessionId = undefined;
        this.stopRotationTimer();
        this.rotation.disconnected();
        this.statusValue = "degraded";
        void this.releaseAudioResources();
        this.onStatus(this.statusValue, "Realtime connection was interrupted.");
        if (droppedSessionId && !this.lifecycleFrozen) {
          void this.markFailed(droppedSessionId, "connection-lost");
        }
      }
    });
    session.transport.on("error", event => {
      if (isCurrent()
        && this.activeWakeAcknowledgementEventId
        && errorEventId(event.error) === this.activeWakeAcknowledgementEventId) {
        this.onRealtimeWakeAckEvent?.({ type: "error", error: event.error });
        return;
      }
      if (isCurrent() && this.statusValue === "connected") {
        this.failClosedAudio(session);
        const droppedSessionId = boundSessionId;
        this.voiceTurns = undefined;
        this.session = undefined;
        this.sessionId = undefined;
        this.externalSessionId = undefined;
        this.stopRotationTimer();
        this.rotation.disconnected();
        const mapped = mapRealtimeConnectionError(event.error);
        this.statusValue = "degraded";
        void this.releaseAudioResources();
        this.onStatus(this.statusValue, mapped.message);
        if (droppedSessionId && !this.lifecycleFrozen) {
          void this.markFailed(droppedSessionId, "transport-error");
        }
      }
    });
    session.transport.on("*", event => {
      if (!isCurrent()) {
        return;
      }

      this.onRealtimeWakeAckEvent?.(event as Record<string, unknown>);
      if (turns) {
        turns.onPlaybackEvent(event);
      }
      if (event.type === "input_audio_buffer.speech_started") {
        const itemId = typeof event.item_id === "string" && event.item_id ? event.item_id : undefined;
        this.userSpeaking = true;
        if (itemId) {
          this.activeSpeechItemId = itemId;
          this.speechStartedAtByItem.set(itemId, this.now());
          if (this.speechStartedAtByItem.size > 32) {
            const oldest = this.speechStartedAtByItem.keys().next().value;
            if (oldest !== undefined) {
              this.speechStartedAtByItem.delete(oldest);
            }
          }
        }
        this.rotation.setUserSpeaking(true, this.now());
      }

      if (event.type === "input_audio_buffer.speech_stopped") {
        const itemId = typeof event.item_id === "string" && event.item_id ? event.item_id : undefined;
        if (!itemId || !this.activeSpeechItemId || this.activeSpeechItemId === itemId) {
          this.userSpeaking = false;
          this.activeSpeechItemId = undefined;
          this.rotation.setUserSpeaking(false, this.now());
        }
      }

      if (event.type === "conversation.item.input_audio_transcription.failed") {
        const itemId = typeof event.item_id === "string" && event.item_id ? event.item_id : undefined;
        if (itemId) {
          this.speechStartedAtByItem.delete(itemId);
        }
        if (!itemId || !this.activeSpeechItemId || this.activeSpeechItemId === itemId) {
          this.userSpeaking = false;
          this.activeSpeechItemId = undefined;
          this.rotation.setUserSpeaking(false, this.now());
        }
        if (turns && this.wakeStateValue === "awake" && this.pendingMuteAfterSpeech && !this.userSpeaking) {
          this.setMicrophoneMuted(true);
        }
      }

      if (event.type === "conversation.item.input_audio_transcription.completed") {
        const itemId = typeof event.item_id === "string" ? event.item_id : "";
        const transcript = typeof event.transcript === "string" ? event.transcript : "";
        const startedAtMs = itemId ? this.speechStartedAtByItem.get(itemId) : undefined;
        if (itemId) {
          this.speechStartedAtByItem.delete(itemId);
        }
        if (!itemId || !this.activeSpeechItemId || this.activeSpeechItemId === itemId) {
          this.userSpeaking = false;
          this.activeSpeechItemId = undefined;
          this.rotation.setUserSpeaking(false, this.now());
        }
        if (turns) {
          const ignoredWakeEcho = this.isWakeAcknowledgementEcho(transcript, startedAtMs);
          const accepted = ignoredWakeEcho
            ? (turns.onTranscript(itemId, "", boundSessionId), false)
            : turns.onTranscript(itemId, transcript, boundSessionId);
          if (this.wakeStateValue === "awake" && (accepted || this.pendingMuteAfterSpeech)) {
            if (this.userSpeaking) {
              this.pendingMuteAfterSpeech = true;
            } else {
              this.setMicrophoneMuted(true);
            }
          }
          return;
        }
        this.queuePersist({
          version: 1,
          eventId: crypto.randomUUID(),
          externalItemId: itemId,
          realtimeSessionId: boundSessionId,
          role: "user",
          modality: "voice",
          status: "completed",
          text: transcript
        });
      }
    });
    session.transport.on("audio_transcript_delta", event => {
      if (playbackOnly() || !isCurrent()) {
        return;
      }
      const responseId = responseIdFromDelta(event);
      if (this.wakeStateValue === "awake" && responseId && !this.activeWakeResponseId) {
        this.activeWakeResponseId = responseId;
      }
      this.appendText(event.itemId, event.delta);
      this.modalityByItem.set(event.itemId, "audioWithTranscript");
      this.queuePersist({
        version: 1,
        eventId: crypto.randomUUID(),
        externalItemId: event.itemId,
        realtimeSessionId: boundSessionId,
        role: "assistant",
        modality: "audioWithTranscript",
        status: "streaming",
        text: this.textByItem.get(event.itemId)
      });
      this.rotation.setAssistantSpeaking(true, this.now());
    });
    session.transport.on("audio", () => {
      if (!isCurrent()) {
        return;
      }
      this.rotation.setAssistantSpeaking(true, this.now());
    });
    session.transport.on("audio_done", () => {
      if (!isCurrent()) {
        return;
      }
      this.rotation.setAssistantSpeaking(false, this.now());
    });
    session.transport.on("output_text_delta", event => {
      if (playbackOnly() || !isCurrent()) {
        return;
      }
      const responseId = responseIdFromDelta(event);
      if (this.wakeStateValue === "awake" && responseId && !this.activeWakeResponseId) {
        this.activeWakeResponseId = responseId;
      }
      this.appendText(event.itemId, event.delta);
      this.modalityByItem.set(event.itemId, "text");
      this.queuePersist({
        version: 1,
        eventId: crypto.randomUUID(),
        externalItemId: event.itemId,
        realtimeSessionId: boundSessionId,
        role: "assistant",
        modality: "text",
        status: "streaming",
        text: this.textByItem.get(event.itemId)
      });
      this.rotation.setAssistantSpeaking(true, this.now());
    });
    session.transport.on("turn_done", event => {
      if (playbackOnly() || !isCurrent()) {
        return;
      }
      if (this.pendingWakeAcknowledgementGeneration !== undefined) {
        this.cancelWakeAcknowledgement();
      }
      const outputItems = event.response?.output;
      const itemId = Array.isArray(outputItems)
        ? [...outputItems].reverse().find(item => typeof item?.id === "string")?.id
        : undefined;
      const completedItemId = itemId ?? [...this.textByItem.keys()].at(-1);
      if (completedItemId) {
        this.queuePersist({
          version: 1,
          eventId: crypto.randomUUID(),
          externalItemId: completedItemId,
          realtimeSessionId: boundSessionId,
          role: "assistant",
          modality: this.modalityByItem.get(completedItemId) ?? "text",
          status: "completed",
          text: this.textByItem.get(completedItemId)
        });
      }
      this.rotation.setAssistantSpeaking(false, this.now());
      const doneResponseId = responseIdFromTurnDone(event);
      const matchesActiveWakeResponse = this.activeWakeResponseId
        ? doneResponseId === this.activeWakeResponseId
        : doneResponseId === undefined;
      if (this.wakeStateValue === "awake" && matchesActiveWakeResponse) {
        this.activeWakeResponseId = undefined;
        this.setWakeState("standby");
        this.setMediaStreamEnabled(this.realtimeMediaStream, false);
        session.mute(true);
      }
    });
    session.transport.on("audio_interrupted", () => {
      if (!playbackOnly() && isCurrent()) {
        this.failClosedAudio(session);
        this.rotation.setAssistantSpeaking(false, this.now());
      }
    });
    session.on("audio_interrupted", () => {
      if (playbackOnly() || !isCurrent()) {
        return;
      }

      this.failClosedAudio(session);
      this.pendingAudioInterruptions.add(session);
      if (this.persistInterruptedFromHistory(session, boundSessionId, session.history)) {
        this.pendingAudioInterruptions.delete(session);
      }
      this.rotation.setAssistantSpeaking(false, this.now());
    });
    session.on("history_updated", history => {
      if (!isCurrent() || !this.pendingAudioInterruptions.has(session)) {
        return;
      }

      if (this.persistInterruptedFromHistory(session, boundSessionId, history)) {
        this.pendingAudioInterruptions.delete(session);
      }
    });
  }

  private appendText(itemId: string, delta: string): void {
    this.textByItem.set(itemId, `${this.textByItem.get(itemId) ?? ""}${delta}`);
  }

  private async startWakeWordDetector(): Promise<void> {
    if (!this.wakeWordDetector || this.wakeWordStarted) {
      return;
    }

    const detector = this.wakeWordDetector;
    await detector.start();
    if (detector.state !== "listening") {
      throw new Error("Local wake-word detector did not enter listening state.");
    }
    this.wakeWordStarted = true;
  }

  private async releaseAudioResources(): Promise<void> {
    this.cancelWakeAcknowledgement();
    const detector = this.wakeWordDetector;
    if (detector && this.wakeWordStarted) {
      try {
        await detector.stop();
      } catch (error) {
        this.onStatus(
          this.statusValue,
          error instanceof Error ? error.message : "Local wake word detector could not be stopped.");
      }
    }
    this.wakeWordStarted = false;
    this.removeWakeWordDetection?.();
    this.removeWakeWordState?.();
    this.removeWakeWordDetection = undefined;
    this.removeWakeWordState = undefined;
    this.wakeWordDetector = undefined;
    this.activeWakeResponseId = undefined;

    const mediaStream = this.realtimeMediaStream;
    this.realtimeMediaStream = undefined;
    this.setMediaStreamEnabled(mediaStream, false);
    for (const track of mediaStream?.getTracks() ?? []) {
      track.stop();
    }
    this.setWakeState("standby");
  }

  private setMediaStreamEnabled(mediaStream: MediaStream | undefined, enabled: boolean): void {
    for (const track of mediaStream?.getTracks() ?? []) {
      track.enabled = enabled;
    }
  }

  private failClosedAudio(
    session: RealtimeSession | undefined,
    nextWakeState: DesktopRealtimeWakeState = "standby"
  ): void {
    this.cancelWakeAcknowledgement();
    this.activeWakeResponseId = undefined;
    this.activeWakeAcknowledgementEventId = undefined;
    this.onRealtimeWakeAckEvent = undefined;
    this.activeSpeechItemId = undefined;
    this.userSpeaking = false;
    this.pendingMuteAfterSpeech = false;
    this.wakeOpenedAtMs = undefined;
    this.speechStartedAtByItem.clear();
    this.setWakeState(nextWakeState);
    this.syncVoicePlaybackPaused();
    if (!this.realtimeMediaStream) {
      return;
    }

    this.setMediaStreamEnabled(this.realtimeMediaStream, false);
    session?.mute(true);
  }

  private finishWakeAcknowledgement(
    session: RealtimeSession,
    generation: number,
    sessionId: string,
    acknowledgementGeneration: number
  ): void {
    if (this.pendingWakeAcknowledgementGeneration !== acknowledgementGeneration
      || !this.isCurrent(session, generation, sessionId)
      || this.statusValue !== "connected") {
      return;
    }

    this.pendingWakeAcknowledgementGeneration = undefined;
    this.activeWakeResponseId = undefined;
    this.activeSpeechItemId = undefined;
    this.userSpeaking = false;
    this.pendingMuteAfterSpeech = false;
    this.wakeOpenedAtMs = this.now();
    this.setWakeState("awake");
    this.syncVoicePlaybackPaused();
    this.setMediaStreamEnabled(this.realtimeMediaStream, true);
    session.mute(false);
  }

  private cancelWakeAcknowledgement(): void {
    if (this.pendingWakeAcknowledgementGeneration === undefined) {
      return;
    }

    this.pendingWakeAcknowledgementGeneration = undefined;
    this.wakeAcknowledgementGeneration++;
    this.syncVoicePlaybackPaused();
    try {
      this.wakeAcknowledgementPlayer?.cancel?.();
    } catch {
      // A failed local cancellation must not reopen the microphone.
    }
  }

  private syncVoicePlaybackPaused(): void {
    this.voiceTurns?.setPlaybackPaused(
      this.rotationPlaybackPaused
      || this.pendingWakeAcknowledgementGeneration !== undefined
      || this.wakeStateValue === "awake"
    );
  }

  private isWakeAcknowledgementEcho(transcript: string, startedAtMs: number | undefined): boolean {
    if (this.wakeOpenedAtMs === undefined || !wakeAcknowledgementEchoPattern.test(transcript)) {
      return false;
    }
    const elapsed = (startedAtMs ?? this.now()) - this.wakeOpenedAtMs;
    return elapsed <= wakeAcknowledgementEchoWindowMs;
  }

  private setWakeState(state: DesktopRealtimeWakeState): void {
    if (this.wakeStateValue === state) {
      return;
    }
    this.wakeStateValue = state;
    this.onWakeStateChange?.(state);
  }

  private isCurrent(session: RealtimeSession, generation: number, sessionId: string): boolean {
    return this.connectionGeneration === generation
      && this.session === session
      && this.sessionId === sessionId;
  }

  private persistInterruptedFromHistory(
    session: RealtimeSession,
    sessionId: string,
    history: readonly unknown[]
  ): boolean {
    const interrupted = [...history].reverse().find(item => {
      if (typeof item !== "object" || item === null) {
        return false;
      }

      const candidate = item as { type?: unknown; role?: unknown; status?: unknown };
      return candidate.type === "message"
        && candidate.role === "assistant"
        && candidate.status === "incomplete";
    }) as {
      itemId?: unknown;
      content?: readonly unknown[];
    } | undefined;
    if (!interrupted || typeof interrupted.itemId !== "string" || !Array.isArray(interrupted.content)) {
      return false;
    }

    const itemId = interrupted.itemId;
    const persisted = this.interruptedItems.get(session) ?? new Set<string>();
    if (persisted.has(itemId)) {
      return true;
    }

    let text: string | undefined;
    let modality: "audioWithTranscript" | "text" = "audioWithTranscript";
    for (const content of interrupted.content) {
      if (typeof content !== "object" || content === null) {
        continue;
      }

      const part = content as { type?: unknown; transcript?: unknown; text?: unknown };
      if (part.type === "output_audio" && typeof part.transcript === "string") {
        text = part.transcript;
        modality = "audioWithTranscript";
        break;
      }

      if (part.type === "output_text" && typeof part.text === "string") {
        text = part.text;
        modality = "text";
      }
    }
    if (text === undefined) {
      // Delta text is only a live preview. Do not turn it into a terminal
      // interrupted message until the SDK history confirms the item content.
      return false;
    }

    persisted.add(itemId);
    this.interruptedItems.set(session, persisted);
    this.queuePersist({
      version: 1,
      eventId: crypto.randomUUID(),
      externalItemId: itemId,
      realtimeSessionId: sessionId,
      role: "assistant",
      modality,
      status: "interrupted",
      text
    });
    return true;
  }

  private async persistEvent(event: NormalizedRealtimeEvent): Promise<void> {
    const lastBatch = this.pendingBatches.at(-1);
    if (lastBatch && lastBatch.events.length < 100) {
      lastBatch.events.push(event);
    } else {
      this.pendingBatches.push({
        events: [event],
        idempotencyKey: crypto.randomUUID()
      });
    }
    this.schedulePersistenceFlush();
  }

  private async markFailed(sessionId: string, reason: string): Promise<void> {
    if (this.terminalizedSessionIds.has(sessionId)) {
      return;
    }
    const existingPendingEnd = this.pendingSessionEnds.get(sessionId);
    if (existingPendingEnd) {
      try {
        await this.persistSessionEnd(existingPendingEnd);
      } catch (error) {
        this.onStatus(this.statusValue, error instanceof Error ? error.message : "Realtime failure could not be persisted.");
      }
      return;
    }
    const pendingEnd: PendingSessionEnd = {
      sessionId,
      reason,
      status: "failed",
      idempotencyKey: crypto.randomUUID()
    };
    try {
      await this.persistSessionEnd(pendingEnd);
    } catch (error) {
      this.onStatus(this.statusValue, error instanceof Error ? error.message : "Realtime failure could not be persisted.");
    }
  }

  private queuePersist(event: NormalizedRealtimeEvent): void {
    void this.persistEvent(event);
  }

  private schedulePersistenceFlush(): void {
    if (this.persistenceTimer) {
      return;
    }

    this.persistenceTimer = setTimeout(() => {
      this.persistenceTimer = undefined;
      void this.flushPendingPersistence();
    }, 25);
  }

  private async flushBatches(): Promise<boolean> {
    while (true) {
      while (this.pendingBatches.length > 0) {
        const batch = this.pendingBatches.shift()!;
        try {
          await this.backend.ingest({
            conversationId: this.conversationId,
            events: batch.events,
            idempotencyKey: batch.idempotencyKey
          });
        } catch (error) {
          this.pendingBatches.unshift(batch);
          this.eventIngestPersistenceFailed = true;
          this.onStatus(
            this.statusValue,
            error instanceof Error ? error.message : "Message persistence failed."
          );
          return false;
        }
      }

      // Let events queued by a transport callback that ran while the final
      // request resolved enter the queue before declaring the flush complete.
      await Promise.resolve();
      if (this.pendingBatches.length === 0) {
        const recoveredEventIngest = this.eventIngestPersistenceFailed;
        this.eventIngestPersistenceFailed = false;
        if (recoveredEventIngest) {
          this.onStatus(this.statusValue);
        }
        return true;
      }
    }
  }

  private startRotationTimer(): void {
    if (this.lifecycleFrozen) {
      return;
    }
    this.stopRotationTimer();
    this.rotationTimer = setInterval(() => {
      void this.rotateIfIdle();
    }, 15_000);
  }

  public async rotateIfIdle(): Promise<void> {
    if (this.lifecycleFrozen || this.rotationOperation) {
      return;
    }

    const operation = this.rotateIfIdleOperation();
    this.rotationOperation = operation;
    try {
      await operation;
    } finally {
      if (this.rotationOperation === operation) {
        this.rotationOperation = undefined;
      }
    }
  }

  private async rotateIfIdleOperation(): Promise<void> {
    if (this.lifecycleFrozen) {
      return;
    }
    const lifecycleGeneration = this.lifecycleGeneration;
    if (!await this.retryPendingSessionEnd()) {
      return;
    }
    if (this.lifecycleFrozen || lifecycleGeneration !== this.lifecycleGeneration) {
      return;
    }

    if (this.voiceTurns?.busy || this.rotation.tick(this.now()) !== "rotation-ready" || !this.rotation.canRotate()) {
      return;
    }

    if (this.rotationProvider) {
      this.rotationPlaybackPaused = true;
      this.syncVoicePlaybackPaused();
      try {
        await this.rotate(lifecycleGeneration);
      } finally {
        this.rotationPlaybackPaused = false;
        this.syncVoicePlaybackPaused();
      }
    } else {
      this.onStatus(this.statusValue, "Realtime session is ready for idle rotation.");
    }
  }

  private stopRotationTimer(): void {
    if (this.rotationTimer) {
      clearInterval(this.rotationTimer);
      this.rotationTimer = undefined;
    }
  }

  private async rotate(expectedLifecycleGeneration = this.lifecycleGeneration): Promise<void> {
    if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration
      || !this.rotationProvider || !this.rotation.canRotate() || !this.sessionId) {
      return;
    }

    const oldSessionId = this.sessionId;
    const oldSession = this.session;
    this.failClosedAudio(oldSession);
    let nextSession: DesktopRealtimeConnectionInput;
    try {
      // Context assembly happens on the backend, so all transcript writes from
      // the old session must be accepted before requesting the next secret.
      if (!await this.flushPendingPersistence()) {
        if (!this.lifecycleFrozen && expectedLifecycleGeneration === this.lifecycleGeneration) {
          this.startRotationTimer();
        }
        return;
      }
      if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
        return;
      }
      nextSession = await this.rotationProvider();
    } catch (error) {
      if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
        return;
      }
      const mapped = mapRealtimeConnectionError(error);
      // Secret/bootstrap failures do not invalidate the active transport.
      this.statusValue = "connected";
      this.startRotationTimer();
      this.onStatus(this.statusValue, mapped.message);
      return;
    }
    if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
      return;
    }
    if (!this.rotation.consumeRotation()) {
      return;
    }

    this.stopRotationTimer();
    let prepared: PreparedRealtimeSession;
    try {
      // Connect and durably acknowledge the replacement before touching the
      // currently usable session. A failed replacement leaves it untouched.
      prepared = await this.prepareSession(nextSession, expectedLifecycleGeneration);
    } catch (error) {
      if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
        return;
      }
      const mapped = mapRealtimeConnectionError(error);
      // Rotation owns the audio boundary from its first await onward. Keep
      // the old session usable only through a later explicit wake request.
      this.statusValue = "connected";
      this.startRotationTimer();
      this.onStatus(this.statusValue, mapped.message);
      return;
    }

    if (this.lifecycleFrozen || expectedLifecycleGeneration !== this.lifecycleGeneration) {
      prepared.session.close();
      if (!this.lifecycleFrozen) {
        await this.markFailed(prepared.sessionId, "rotation-superseded");
      }
      return;
    }

    if (this.session !== oldSession || this.sessionId !== oldSessionId) {
      prepared.session.close();
      await this.markFailed(prepared.sessionId, "rotation-superseded");
      return;
    }

    this.activate(prepared);
    const pendingEnd: PendingSessionEnd = {
      sessionId: oldSessionId,
      reason: "idle-50-minute-rotation",
      status: "rotated",
      idempotencyKey: crypto.randomUUID()
    };
    try {
      await this.persistSessionEnd(pendingEnd);
    } catch (error) {
      // The generation was already swapped, so closing the old transport is
      // safe even when its durable terminal update needs a later retry.
      oldSession?.close();
      const mapped = mapRealtimeConnectionError(error);
      this.statusValue = "connected";
      this.startRotationTimer();
      this.onStatus(this.statusValue, mapped.message);
      return;
    }
    oldSession?.close();
  }

  private async retryPendingSessionEnd(): Promise<boolean> {
    const sessionIds = new Set([
      ...this.pendingSessionEnds.keys(),
      ...this.pendingSessionEndOperations.keys()
    ]);
    if (sessionIds.size === 0) {
      return true;
    }

    let succeeded = true;
    let lastError: unknown;
    for (const sessionId of sessionIds) {
      const pendingEnd = this.pendingSessionEnds.get(sessionId);
      const inFlight = this.pendingSessionEndOperations.get(sessionId);
      if (!pendingEnd && !inFlight) {
        continue;
      }

      try {
        if (inFlight) {
          await inFlight.promise;
        } else {
          await this.persistSessionEnd(pendingEnd!);
        }
      } catch (error) {
        succeeded = false;
        lastError = error;
      }
    }
    try {
      if (!succeeded) {
        throw lastError ?? new Error("Realtime session end persistence failed.");
      }
      this.onStatus(this.statusValue);
      return true;
    } catch (error) {
      this.onStatus(this.statusValue, mapRealtimeConnectionError(error).message);
      return false;
    }
  }

  private async persistSessionEnd(pendingEnd: PendingSessionEnd): Promise<void> {
    const existingOperation = this.pendingSessionEndOperations.get(pendingEnd.sessionId);
    if (existingOperation) {
      return await existingOperation.promise;
    }

    const operationEnd = this.pendingSessionEnds.get(pendingEnd.sessionId) ?? pendingEnd;
    const request = Promise.resolve().then(async () => {
      await this.backend.markEnded(operationEnd);
    });
    const operation = request.finally(() => {
      if (this.pendingSessionEndOperations.get(operationEnd.sessionId)?.promise === operation) {
        this.pendingSessionEndOperations.delete(operationEnd.sessionId);
      }
    });
    this.pendingSessionEndOperations.set(operationEnd.sessionId, { pendingEnd: operationEnd, promise: operation });
    try {
      await operation;
      if (this.pendingSessionEnds.get(operationEnd.sessionId)?.idempotencyKey === operationEnd.idempotencyKey) {
        this.pendingSessionEnds.delete(operationEnd.sessionId);
      }
      this.confirmedSessions.delete(operationEnd.sessionId);
      this.terminalizedSessionIds.add(operationEnd.sessionId);
    } catch (error) {
      const current = this.pendingSessionEnds.get(operationEnd.sessionId);
      if (!current || current.idempotencyKey === operationEnd.idempotencyKey) {
        this.pendingSessionEnds.set(operationEnd.sessionId, operationEnd);
      }
      throw error;
    }
  }
}
