import { strict as assert } from "node:assert";
import { test } from "node:test";
import type { NormalizedRealtimeEvent, RealtimeSession } from "@jarvis/realtime-agent";
import { ensureConversation } from "./conversation-flow.js";
import { DesktopActionRunner } from "./control-panel.js";
import {
  canSendRealtimeText,
  canSendTextMessage,
  RealtimeAutoConnectGate,
  RealtimeConnectGate
} from "./realtime-connect-flow.js";
import {
  DesktopRealtimeController,
  mapRealtimeCancelResponse,
  mapRealtimeTaskStatusResponse
} from "./realtime.js";
import {
  IpcWakeWordDetector,
  builtInWakeWord,
  type WakeWordBridge,
  type WakeWordDetector,
  type WakeWordState
} from "./wake-word.js";

type Listener = (...args: never[]) => void;

test("ensureConversation creates once and lets the first connect continue", async () => {
  const created = { id: "conversation-created" };
  let createCalls = 0;

  const result = await ensureConversation(undefined, async () => {
    createCalls++;
    return created;
  });

  assert.equal(result, created);
  assert.equal(createCalls, 1);
});

test("Realtime connect gate collapses concurrent connect attempts into one session bootstrap", async () => {
  const gate = new RealtimeConnectGate();
  let release: (() => void) | undefined;
  let connectCalls = 0;
  const first = gate.run(async () => {
    connectCalls++;
    await new Promise<void>(resolve => {
      release = resolve;
    });
  });
  const second = gate.run(async () => {
    connectCalls++;
  });

  await Promise.resolve();

  assert.equal(first, second);
  assert.equal(connectCalls, 1);
  assert.equal(gate.isRunning, true);

  release?.();
  await first;

  assert.equal(gate.isRunning, false);
});

test("Realtime connect gate freezes new work and lets shutdown await its owned connection", async () => {
  const gate = new RealtimeConnectGate();
  let release: (() => void) | undefined;
  const current = gate.run(async () => {
    await new Promise<void>(resolve => { release = resolve; });
  });

  gate.freeze();
  assert.equal(gate.isFrozen, true);
  await assert.rejects(() => gate.run(async () => undefined), /shutdown/);

  const completion = gate.waitForCompletion(100);
  await Promise.resolve();
  release?.();
  assert.equal(await current, undefined);
  assert.equal(await completion, true);
  assert.equal(gate.isRunning, false);
});

test("startup voice connection runs once and leaves manual retry available after failure", async () => {
  const connectGate = new RealtimeConnectGate();
  const startupGate = new RealtimeAutoConnectGate();
  let attempts = 0;
  let failStartup = true;
  const connect = async (): Promise<void> => {
    attempts++;
    if (failStartup) {
      throw new Error("startup connection failed");
    }
  };

  const first = startupGate.run(connect);
  const duplicate = startupGate.run(connect);
  assert.ok(first);
  assert.equal(duplicate, first);
  await assert.rejects(first, /startup connection failed/);
  assert.equal(attempts, 1);

  // React effect replay/rerender must not start another automatic session.
  assert.equal(startupGate.run(connect), undefined);

  // The normal user-facing connect path still uses the single-flight gate and
  // can retry after the one-shot startup attempt fails.
  failStartup = false;
  await connectGate.run(connect);
  assert.equal(attempts, 2);
});

test("manual connect during startup restore settles through one shared attempt", async () => {
  const connectGate = new RealtimeConnectGate();
  const startupGate = new RealtimeAutoConnectGate();
  const actionRunner = new DesktopActionRunner();
  let finishRestore!: (restored: boolean) => void;
  const restoration = new Promise<boolean>(resolve => { finishRestore = resolve; });
  let connectCalls = 0;
  const connect = async (): Promise<void> => { connectCalls++; };
  const startup = startupGate.run(async () => {
    if (!await restoration) {
      return;
    }
    await actionRunner.run("realtime-connect", () => connectGate.run(connect));
  });

  assert.ok(startup);
  await Promise.resolve();
  const manual = actionRunner.run("realtime-connect", () => connectGate.run(connect));
  finishRestore(true);

  let timeout: ReturnType<typeof setTimeout> | undefined;
  const pendingTimeout = new Promise<false>(resolve => {
    timeout = setTimeout(() => resolve(false), 100);
  });
  const settled = await Promise.race([
    Promise.all([startup, manual]).then(() => true, () => false),
    pendingTimeout
  ]);
  if (timeout) {
    clearTimeout(timeout);
  }

  assert.equal(settled, true, "startup restore and manual connect must not deadlock");
  assert.equal(connectCalls, 1);
});

test("typed Realtime input is accepted only by one fully connected session", () => {
  assert.equal(canSendRealtimeText("disconnected", false), false);
  assert.equal(canSendRealtimeText("connecting", true), false);
  assert.equal(canSendRealtimeText("degraded", false), false);
  assert.equal(canSendRealtimeText("connected", true), false);
  assert.equal(canSendRealtimeText("connected", false), true);
});

test("Text-First Agent mode allows sending text without connecting Realtime voice", () => {
  assert.equal(canSendTextMessage(false, "disconnected", false, false, true), false);
  assert.equal(canSendTextMessage(true, "disconnected", false, false, true), true);
  assert.equal(canSendTextMessage(true, "degraded", false, false, true), true);
  assert.equal(canSendTextMessage(true, "disconnected", false, true, true), false);
  assert.equal(canSendTextMessage(true, "disconnected", false, false, false), false);
  assert.equal(canSendTextMessage(true, "connected", false, false, false), true);
});

test("maps full backend task responses to the strict Realtime status contract", () => {
  assert.deepEqual(
    mapRealtimeTaskStatusResponse({
      id: "0198b0a1-0000-7000-8000-000000000001",
      status: "waitingForApproval",
      progressSummary: "等待用户确认",
      resultSummary: "must not leak",
      errorMessage: "must not leak"
    }),
    {
      taskId: "0198b0a1-0000-7000-8000-000000000001",
      status: "waitingForApproval",
      progressSummary: "等待用户确认",
      requiresUserAction: true
    }
  );
  assert.deepEqual(
    mapRealtimeTaskStatusResponse({
      taskId: "0198b0a1-0000-7000-8000-000000000002",
      status: "running",
      progressSummary: null
    }),
    {
      taskId: "0198b0a1-0000-7000-8000-000000000002",
      status: "running",
      progressSummary: null,
      requiresUserAction: false
    }
  );
});

test("maps cancellation responses without leaking the backend task id", () => {
  assert.deepEqual(
    mapRealtimeCancelResponse({
      taskId: "0198b0a1-0000-7000-8000-000000000003",
      accepted: true,
      status: "cancellationRequested"
    }),
    { accepted: true, status: "cancellationRequested" }
  );
});

test("rejects malformed backend responses before they reach Realtime tools", () => {
  assert.throws(
    () => mapRealtimeTaskStatusResponse({ status: "running", progressSummary: null }),
    /Invalid Realtime task status response/
  );
  assert.throws(
    () => mapRealtimeTaskStatusResponse({ id: "0198b0a1-0000-7000-8000-000000000004", status: "running", progressSummary: 1 }),
    /Invalid Realtime task status response/
  );
  assert.throws(
    () => mapRealtimeCancelResponse({ accepted: "true", status: "cancelled" }),
    /Invalid Realtime cancellation response/
  );
});

class FakeTransport {
  public readonly sentEvents: unknown[] = [];
  private readonly listeners = new Map<string, Listener[]>();

  public on(event: string, listener: Listener): this {
    this.listeners.set(event, [...(this.listeners.get(event) ?? []), listener]);
    return this;
  }

  public emit(event: string, ...args: unknown[]): void {
    for (const listener of this.listeners.get(event) ?? []) {
      listener(...(args as never[]));
    }
  }

  public sendEvent(event: unknown): void {
    this.sentEvents.push(event);
  }
}

class FakeSession {
  public readonly transport = new FakeTransport();
  public readonly calls: string[] = [];
  public connectInput: unknown;
  public history: unknown[] = [];
  private readonly listeners = new Map<string, Listener[]>();

  public constructor(
    private readonly emitSessionCreated = true,
    private readonly connectError?: Error,
    private readonly deferSessionCreated = false
  ) {}

  public async connect(input?: unknown): Promise<void> {
    this.connectInput = input;
    if (this.connectError) {
      throw this.connectError;
    }

    if (this.emitSessionCreated) {
      const emitCreated = () => {
        this.transport.emit("*", { type: "session.created", session: { id: "external-scripted" } });
      };
      if (this.deferSessionCreated) {
        await Promise.resolve();
        setImmediate(emitCreated);
      } else {
        emitCreated();
      }
    }
  }

  public on(event: string, listener: Listener): this {
    this.listeners.set(event, [...(this.listeners.get(event) ?? []), listener]);
    return this;
  }

  public emit(event: string, ...args: unknown[]): void {
    for (const listener of this.listeners.get(event) ?? []) {
      listener(...(args as never[]));
    }
  }

  public interrupt(): void {
    this.calls.push("interrupt");
  }

  public close(): void {
    this.calls.push("close");
  }

  public mute(muted = true): void {
    this.calls.push(`mute:${muted}`);
  }
}

function fakeMediaStream(): { stream: MediaStream; track: MediaStreamTrack; stopCalls: () => number } {
  let enabled = true;
  let stopped = false;
  let stopCalls = 0;
  const track = {
    get enabled() {
      return enabled && !stopped;
    },
    set enabled(value: boolean) {
      enabled = value;
    },
    stop: () => {
      stopCalls++;
      stopped = true;
    }
  } as unknown as MediaStreamTrack;
  const stream = {
    getTracks: () => [track]
  } as unknown as MediaStream;
  return { stream, track, stopCalls: () => stopCalls };
}

function fakeWakeWordDetector(): {
  detector: WakeWordDetector;
  detect: () => void;
  fail: () => void;
  failNextStart: () => void;
  started: boolean;
  startCalls: () => number;
  stopped: boolean;
} {
  let onDetected: (() => void) | undefined;
  let onStateChange: ((state: WakeWordState) => void) | undefined;
  let state: WakeWordState = "stopped";
  let started = false;
  let startCalls = 0;
  let shouldFailNextStart = false;
  let stopped = false;
  const detector: WakeWordDetector = {
    get state() {
      return state;
    },
    start: async () => {
      startCalls++;
      if (shouldFailNextStart) {
        shouldFailNextStart = false;
        state = "error";
        throw new Error("native detector unavailable");
      }
      state = "starting";
      started = true;
      state = "listening";
      onStateChange?.("listening");
    },
    stop: async () => {
      stopped = true;
      state = "stopped";
      onStateChange?.("stopped");
    },
    onDetected: listener => {
      onDetected = listener;
      return () => {
        onDetected = undefined;
      };
    },
    onStateChange: listener => {
      onStateChange = listener;
      return () => {
        onStateChange = undefined;
      };
    }
  };
  return {
    detector,
    detect: () => onDetected?.(),
    fail: () => {
      state = "error";
      onStateChange?.("error");
    },
    failNextStart: () => {
      shouldFailNextStart = true;
    },
    get started() {
      return started;
    },
    startCalls: () => startCalls,
    get stopped() {
      return stopped;
    }
  };
}

test("delegate diagnostics bind provider acknowledgments and SDK calls to the active transport", async () => {
  const session = new FakeSession();
  const observations: unknown[] = [];
  const controller = new DesktopRealtimeController("conversation-observer", {
    markConnected: async () => undefined, markEnded: async () => undefined, ingest: async () => undefined
  }, () => undefined, undefined, () => session as unknown as RealtimeSession, undefined, undefined, undefined,
  value => observations.push(value));
  const response = { type: "response.done", response: {
    status: "completed", output: [{ type: "message", content: [{ type: "output_text" }] }]
  } };
  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000081", clientSecret: "scripted",
      model: "model", voice: "voice", instructions: "context"
    });
    session.transport.emit("*", { type: "session.updated", session: { tools: [{ type: "function", name: "delegate_task" }] } });
    session.transport.emit("*", response);
    session.transport.emit("function_call", { name: "delegate_task" });
    session.transport.emit("*", { type: "response.done", response: {
      status: "completed", output: [{ type: "function_call", name: "delegate_task" }]
    } });
    assert.deepEqual(observations.at(-1), {
      delegateToolAdvertised: 1, delegateTextResponseCount: 1, delegateToolResponseCount: 1, delegateSdkCallCount: 1
    });
  } finally {
    await controller.disconnect();
  }
  session.transport.emit("*", response);
  assert.equal(observations.length, 3);
});

test("Desktop controller keeps application-owned realtime audio muted until wake and remutes after one turn", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let transportCreated = false;
  const controller = new DesktopRealtimeController(
    "conversation-wake-word",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    (_agent, options) => {
      transportCreated = typeof options.transport !== "string";
      return fakeSession as unknown as RealtimeSession;
    },
    mediaStream => {
      assert.equal(mediaStream, stream);
      assert.equal(track.enabled, false);
      return new FakeTransport() as never;
    }
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000081",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    assert.equal(transportCreated, true);
    assert.equal(track.enabled, false);
    assert.equal(wakeWord.started, true);

    wakeWord.detect();
    assert.equal(track.enabled, true);
    assert.equal(controller.wakeState, "awake");
    fakeSession.transport.emit("turn_done", { response: { output: [] } });
    assert.equal(track.enabled, false);
    assert.equal(controller.wakeState, "standby");
  } finally {
    await controller.disconnect();
  }

  assert.equal(wakeWord.stopped, true);
  assert.equal(track.enabled, false);
});

test("Desktop controller acknowledges one wake before opening the realtime microphone", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let resolveAcknowledgement: (() => void) | undefined;
  const acknowledgement = new Promise<void>(resolve => {
    resolveAcknowledgement = resolve;
  });
  let acknowledgementCalls = 0;
  const controller = new DesktopRealtimeController(
    "conversation-wake-acknowledgement",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer({
    play: () => {
      acknowledgementCalls++;
      return acknowledgement;
    }
  });
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000094",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    wakeWord.detect();
    assert.equal(acknowledgementCalls, 1);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);

    resolveAcknowledgement?.();
    await acknowledgement;
    await Promise.resolve();

    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);

    fakeSession.transport.emit("turn_done", { response: { output: [] } });
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);

    wakeWord.detect();
    assert.equal(acknowledgementCalls, 2);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller continues listening when wake acknowledgement fails", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let acknowledgementCalls = 0;
  const controller = new DesktopRealtimeController(
    "conversation-wake-acknowledgement-failure",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer({
    play: () => {
      acknowledgementCalls++;
      return Promise.reject(new Error("speech synthesis unavailable"));
    }
  });
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000095",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(acknowledgementCalls, 1);
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller keeps a late wake acknowledgement muted after interruption", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let resolveAcknowledgement: (() => void) | undefined;
  const acknowledgement = new Promise<void>(resolve => {
    resolveAcknowledgement = resolve;
  });
  let cancellationCalls = 0;
  const controller = new DesktopRealtimeController(
    "conversation-wake-acknowledgement-interrupt",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer({
    play: () => acknowledgement,
    cancel: () => { cancellationCalls++; }
  });
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000096",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    assert.equal(track.enabled, false);
    assert.equal(controller.wakeState, "standby");

    controller.interrupt();
    assert.equal(cancellationCalls, 1);
    resolveAcknowledgement?.();
    await acknowledgement;
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(track.enabled, false);
    assert.equal(controller.wakeState, "standby");
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller keeps a late wake acknowledgement muted after disconnect", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let resolveAcknowledgement: (() => void) | undefined;
  const acknowledgement = new Promise<void>(resolve => {
    resolveAcknowledgement = resolve;
  });
  let cancellationCalls = 0;
  const controller = new DesktopRealtimeController(
    "conversation-wake-acknowledgement-disconnect",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer({
    play: () => acknowledgement,
    cancel: () => { cancellationCalls++; }
  });
  controller.setWakeWordDetector(wakeWord.detector);

  await controller.connect({
    realtimeSessionId: "00000000-0000-0000-0000-000000000098",
    clientSecret: "ek_scripted",
    model: "model",
    voice: "voice",
    instructions: "server context",
    mediaStream: stream
  });

  wakeWord.detect();
  const disconnecting = controller.disconnect();
  assert.equal(cancellationCalls, 1);
  resolveAcknowledgement?.();
  await acknowledgement;
  await disconnecting;

  assert.equal(track.enabled, false);
  assert.equal(controller.wakeState, "standby");
  assert.equal(controller.status, "disconnected");
});

test("Desktop controller keeps a late wake acknowledgement muted after turn completion", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let resolveAcknowledgement: (() => void) | undefined;
  const acknowledgement = new Promise<void>(resolve => {
    resolveAcknowledgement = resolve;
  });
  const controller = new DesktopRealtimeController(
    "conversation-wake-acknowledgement-turn-done",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer({ play: () => acknowledgement });
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000097",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    fakeSession.transport.emit("turn_done", { response: { output: [] } });
    resolveAcknowledgement?.();
    await acknowledgement;
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(track.enabled, false);
    assert.equal(controller.wakeState, "standby");
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller accepts one detection per awake turn and rearms after completion", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const wakeStates: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-single-turn",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector, state => wakeStates.push(state));

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000085",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    wakeWord.detect();
    fakeSession.transport.emit("turn_done", { response: { output: [] } });
    fakeSession.transport.emit("turn_done", { response: { output: [] } });

    assert.deepEqual(wakeStates, ["standby", "awake", "standby"]);
    assert.equal(track.enabled, false);

    wakeWord.detect();
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller ignores a late completion from the previous wake response", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-late-response-done",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000090",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    fakeSession.transport.emit("turn_started", {
      providerData: { response: { id: "response-1" } }
    });
    fakeSession.transport.emit("turn_done", { response: { id: "response-1", output: [] } });
    assert.equal(controller.wakeState, "standby");

    wakeWord.detect();
    fakeSession.transport.emit("turn_started", {
      providerData: { response: { id: "response-2" } }
    });
    fakeSession.transport.emit("turn_done", { response: { id: "response-1", output: [] } });
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);

    fakeSession.transport.emit("turn_done", { response: { id: "response-2", output: [] } });
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller ignores a late completion after interrupting the previous wake response", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-late-response-interrupt",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000091",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    fakeSession.transport.emit("turn_started", {
      providerData: { response: { id: "response-interrupted" } }
    });
    controller.interrupt();
    assert.equal(controller.wakeState, "standby");

    wakeWord.detect();
    fakeSession.transport.emit("turn_started", {
      providerData: { response: { id: "response-next" } }
    });
    fakeSession.transport.emit("turn_done", {
      response: { id: "response-interrupted", output: [] }
    });
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);

    fakeSession.transport.emit("turn_done", { response: { id: "response-next", output: [] } });
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller fails closed when an awake turn is explicitly interrupted", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-wake-word-interrupt",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000083",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    assert.equal(track.enabled, true);
    assert.equal(controller.wakeState, "awake");

    controller.interrupt();

    assert.equal(track.enabled, false);
    assert.equal(controller.wakeState, "standby");
    assert.equal(fakeSession.calls.at(-1), "interrupt");
    assert.equal(fakeSession.calls.at(-2), "mute:true");
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller fails closed on both realtime audio interruption event paths", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-wake-word-audio-interrupted",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000084",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });

    wakeWord.detect();
    fakeSession.transport.emit("audio_interrupted");
    assert.equal(track.enabled, false);
    assert.equal(controller.wakeState, "standby");

    wakeWord.detect();
    fakeSession.emit("audio_interrupted");
    assert.equal(track.enabled, false);
    assert.equal(controller.wakeState, "standby");
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller exposes a fatal wake error and mutes the active voice turn", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-wake-word-error",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000086",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    assert.equal(controller.wakeState, "awake");

    wakeWord.fail();

    assert.equal(controller.wakeState, "error");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller can explicitly retry a failed wake detector", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-wake-word-retry",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000088",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    wakeWord.fail();
    assert.equal(controller.wakeState, "error");

    await controller.retryWakeWord();

    assert.equal(wakeWord.startCalls(), 2);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
    wakeWord.detect();
    assert.equal(controller.wakeState, "awake");
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller keeps wake audio closed when an explicit retry fails", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-wake-word-retry-failure",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000089",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.fail();
    wakeWord.failNextStart();

    await assert.rejects(
      controller.retryWakeWord(),
      /本地中文唤醒词检测不可用/
    );

    assert.equal(wakeWord.startCalls(), 2);
    assert.equal(controller.wakeState, "error");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller does not accept a stale detector retry after a fatal bridge error", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  let startCalls = 0;
  let errorListener: ((message: string) => void) | undefined;
  let resolvePendingStart: (() => void) | undefined;
  const bridge: WakeWordBridge = {
    startWakeWordDetection: () => {
      startCalls++;
      if (startCalls === 1) {
        return Promise.resolve();
      }
      return new Promise<void>(resolve => {
        resolvePendingStart = resolve;
      });
    },
    stopWakeWordDetection: async () => undefined,
    onWakeWordDetected: () => () => undefined,
    onWakeWordError: listener => {
      errorListener = listener;
      return () => {
        errorListener = undefined;
      };
    }
  };
  const detector = new IpcWakeWordDetector(bridge, builtInWakeWord);
  const controller = new DesktopRealtimeController(
    "conversation-stale-detector-retry",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000090",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    errorListener?.("native detector failed");
    assert.equal(controller.wakeState, "error");

    const staleRetry = controller.retryWakeWord();
    assert.equal(startCalls, 2);
    errorListener?.("native detector failed during retry");
    resolvePendingStart?.();

    await assert.rejects(staleRetry, /本地中文唤醒词检测不可用/);
    assert.equal(controller.wakeState, "error");
    assert.equal(track.enabled, false);

    const explicitRetry = controller.retryWakeWord();
    assert.equal(startCalls, 3);
    resolvePendingStart?.();
    await explicitRetry;
    assert.equal(controller.wakeState, "standby");
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller releases owned audio after a failed connect", async () => {
  const failedSession = new FakeSession(false, new Error("network unavailable"));
  const { stream, stopCalls } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-wake-word-failure",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => failedSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  await assert.rejects(
    controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000082",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    }),
    /network unavailable/
  );
  assert.equal(stopCalls() > 0, true);
});

test("shutdown-frozen connect does not emit a second failed terminal after Main compensation", async () => {
  const fakeSession = new FakeSession();
  const wakeWord = fakeWakeWordDetector();
  let releaseConnected!: () => void;
  let connectedStarted!: () => void;
  const connectedStartedPromise = new Promise<void>(resolve => { connectedStarted = resolve; });
  const connectedGate = new Promise<void>(resolve => { releaseConnected = resolve; });
  let endedCalls = 0;
  const controller = new DesktopRealtimeController(
    "conversation-shutdown-connect",
    {
      markConnected: async () => {
        connectedStarted();
        await connectedGate;
      },
      markEnded: async () => {
        endedCalls++;
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  const connecting = controller.connect({
    realtimeSessionId: "00000000-0000-0000-0000-000000000083",
    clientSecret: "ek_scripted",
    model: "model",
    voice: "voice",
    instructions: "server context"
  });
  await connectedStartedPromise;
  controller.freezeForShutdown();
  releaseConnected();
  await assert.rejects(connecting, /shutdown/);
  assert.equal(endedCalls, 0);
  assert.equal(fakeSession.calls.includes("close"), true);
});

test("a confirmed session is terminalized when selection changes before connect activation", async () => {
  const fakeSession = new FakeSession();
  let startWakeWord!: () => void;
  const wakeWordStarted = new Promise<void>(resolve => { startWakeWord = resolve; });
  let releaseWakeWord!: () => void;
  const wakeWordGate = new Promise<void>(resolve => { releaseWakeWord = resolve; });
  let wakeState: WakeWordState = "stopped";
  const wakeWord: WakeWordDetector = {
    get state() {
      return wakeState;
    },
    start: async () => {
      startWakeWord();
      await wakeWordGate;
      wakeState = "listening";
    },
    stop: async () => {
      wakeState = "stopped";
    },
    onDetected: () => () => undefined,
    onStateChange: () => () => undefined
  };
  const endedSessionIds: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-selection-race",
    {
      markConnected: async () => undefined,
      markEnded: async input => {
        endedSessionIds.push(input.sessionId);
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );
  controller.setWakeWordDetector(wakeWord);

  const connecting = controller.connect({
    realtimeSessionId: "00000000-0000-0000-0000-000000000084",
    clientSecret: "ek_scripted",
    model: "model",
    voice: "voice",
    instructions: "server context"
  });
  await wakeWordStarted;

  const disconnecting = controller.disconnect("conversation-switch");
  assert.equal(await disconnecting, true);
  releaseWakeWord();
  await assert.rejects(connecting, /shutdown/);

  assert.deepEqual(endedSessionIds, ["00000000-0000-0000-0000-000000000084"]);
  assert.equal(controller.status, "disconnected");
  assert.equal(fakeSession.calls.filter(call => call === "close").length >= 1, true);
});

test("Desktop controller uses the injected session and preserves typed persistence order", async () => {
  const fakeSession = new FakeSession();
  const lifecycle: string[] = [];
  let agentInstructions = "";
  const controller = new DesktopRealtimeController(
    "conversation-1",
    {
      markConnected: async input => {
        lifecycle.push(`connected:${input.externalSessionId}`);
      },
      markEnded: async input => {
        lifecycle.push(`ended:${input.status}`);
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    agent => {
      agentInstructions = typeof agent.instructions === "string" ? agent.instructions : "";
      return fakeSession as unknown as RealtimeSession;
    }
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000001",
      clientSecret: "ek_scripted",
      webRtcUrl: "https://api.openai.com/v1/realtime/calls",
      model: "model",
      voice: "voice",
      instructions: "server context with preferences"
    });
    assert.equal(controller.status, "connected");
    assert.equal(agentInstructions, "server context with preferences");
    assert.deepEqual(fakeSession.connectInput, {
      apiKey: "ek_scripted",
      model: "model",
      url: "https://api.openai.com/v1/realtime/calls"
    });
    assert.deepEqual(lifecycle, ["connected:external-scripted"]);

    await controller.sendTyped("继续", async text => {
      lifecycle.push(`persist:${text}`);
    });
    assert.deepEqual(lifecycle, ["connected:external-scripted", "persist:继续"]);
    assert.deepEqual(fakeSession.calls, ["interrupt"]);
    assert.equal(fakeSession.transport.sentEvents.length, 2);
    assert.deepEqual(fakeSession.transport.sentEvents[1], {
      type: "response.create",
      response: { output_modalities: ["text"] }
    });
  } finally {
    await controller.disconnect();
  }

  assert.deepEqual(fakeSession.calls, ["interrupt", "close"]);
  assert.deepEqual(lifecycle, [
    "connected:external-scripted",
    "persist:继续",
    "ended:disconnected"
  ]);
});

test("Desktop controller rejects a connection without the actual WebRTC session id", async () => {
  const fakeSession = new FakeSession(false);
  let connectedExternalSessionId = "";
  const controller = new DesktopRealtimeController(
    "conversation-1",
    {
      markConnected: async input => {
        connectedExternalSessionId = input.externalSessionId;
      },
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  await assert.rejects(
    controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000002",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    }),
    /actual WebRTC session id/
  );
  assert.equal(connectedExternalSessionId, "");
});

test("transport disconnect fails closed synchronously before asynchronous cleanup", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-transport-disconnect",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000092",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    assert.equal(controller.wakeState, "awake");

    fakeSession.transport.emit("connection_change", "disconnected");
    const stateAtDisconnect = controller.wakeState;
    const trackAtDisconnect = track.enabled;
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(stateAtDisconnect, "standby");
    assert.equal(trackAtDisconnect, false);
    assert.equal(controller.status, "degraded");
    assert.equal(controller.persistenceRetryReason, undefined);
  } finally {
    await controller.disconnect();
  }
});

test("transport error fails closed synchronously before reporting degraded", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-transport-error",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000093",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    assert.equal(controller.wakeState, "awake");

    fakeSession.transport.emit("error", { type: "error", error: new Error("provider unavailable") });
    const stateAtError = controller.wakeState;
    const trackAtError = track.enabled;

    assert.equal(stateAtError, "standby");
    assert.equal(trackAtError, false);
    assert.equal(controller.status, "degraded");
    assert.equal(controller.persistenceRetryReason, undefined);
  } finally {
    await controller.disconnect();
  }
});

test("Desktop controller waits for session.created emitted after connect resolves", async () => {
  const fakeSession = new FakeSession(true, undefined, true);
  let connectedExternalSessionId = "";
  const controller = new DesktopRealtimeController(
    "conversation-deferred-session-id",
    {
      markConnected: async input => {
        connectedExternalSessionId = input.externalSessionId;
      },
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000003",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    assert.equal(connectedExternalSessionId, "external-scripted");
  } finally {
    await controller.disconnect();
  }
});

test("rotation marks the replacement connected before closing the old session", async () => {
  const first = new FakeSession();
  const second = new FakeSession();
  const sessions = [first, second];
  const lifecycle: string[] = [];
  let sessionIndex = 0;
  let now = 0;
  const controller = new DesktopRealtimeController(
    "conversation-rotation",
    {
      markConnected: async input => lifecycle.push(`connected:${input.sessionId}`),
      markEnded: async input => lifecycle.push(`ended:${input.sessionId}:${input.status}`),
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => sessions[sessionIndex++] as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000011",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    controller.setRotationProvider(async () => ({
      realtimeSessionId: "00000000-0000-0000-0000-000000000012",
      clientSecret: "ek_scripted-2",
      model: "model",
      voice: "voice",
      instructions: "server context after rotation"
    }));
    now = 50 * 60 * 1000;

    await controller.rotateIfIdle();

    // A late disconnect from the old transport must not tear down the new one.
    first.transport.emit("connection_change", "disconnected");
    await new Promise(resolve => setImmediate(resolve));

    assert.deepEqual(lifecycle, [
      "connected:00000000-0000-0000-0000-000000000011",
      "connected:00000000-0000-0000-0000-000000000012",
      "ended:00000000-0000-0000-0000-000000000011:rotated"
    ]);
    assert.deepEqual(first.calls, ["close"]);
    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-000000000012");
  } finally {
    await controller.disconnect();
  }
});

test("a pending old rotation end blocks the current terminal until one ordered retry completes", async () => {
  const first = new FakeSession();
  const second = new FakeSession();
  const sessions = [first, second];
  const lifecycle: string[] = [];
  let sessionIndex = 0;
  let now = 0;
  let releaseOldEnd!: () => void;
  let oldEndStarted!: () => void;
  const oldEndStartedPromise = new Promise<void>(resolve => { oldEndStarted = resolve; });
  const oldEndGate = new Promise<void>(resolve => { releaseOldEnd = resolve; });
  const controller = new DesktopRealtimeController(
    "conversation-rotation-end-order",
    {
      markConnected: async input => lifecycle.push(`connected:${input.sessionId}`),
      markEnded: async input => {
        lifecycle.push(`ended:${input.sessionId}:${input.status}`);
        if (input.sessionId === "00000000-0000-0000-0000-000000000013") {
          oldEndStarted();
          await oldEndGate;
        }
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => sessions[sessionIndex++] as unknown as RealtimeSession
  );

  await controller.connect({
    realtimeSessionId: "00000000-0000-0000-0000-000000000013",
    clientSecret: "ek_scripted",
    model: "model",
    voice: "voice",
    instructions: "server context"
  });
  controller.setRotationProvider(async () => ({
    realtimeSessionId: "00000000-0000-0000-0000-000000000014",
    clientSecret: "ek_scripted-2",
    model: "model",
    voice: "voice",
    instructions: "server context after rotation"
  }));
  now = 50 * 60 * 1000;

  const rotating = controller.rotateIfIdle();
  await oldEndStartedPromise;
  const disconnecting = controller.disconnect("desktop-quit");
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.deepEqual(lifecycle, [
    "connected:00000000-0000-0000-0000-000000000013",
    "connected:00000000-0000-0000-0000-000000000014",
    "ended:00000000-0000-0000-0000-000000000013:rotated"
  ]);

  releaseOldEnd();
  await rotating;
  assert.equal(await disconnecting, true);
  assert.deepEqual(lifecycle, [
    "connected:00000000-0000-0000-0000-000000000013",
    "connected:00000000-0000-0000-0000-000000000014",
    "ended:00000000-0000-0000-0000-000000000013:rotated",
    "ended:00000000-0000-0000-0000-000000000014:disconnected"
  ]);
});

test("failed rotation keeps the old session open and does not end it", async () => {
  const first = new FakeSession();
  const failedReplacement = new FakeSession(false, new Error("network unavailable"));
  const sessions = [first, failedReplacement];
  const lifecycle: string[] = [];
  let sessionIndex = 0;
  let now = 0;
  const controller = new DesktopRealtimeController(
    "conversation-rotation-failure",
    {
      markConnected: async input => lifecycle.push(`connected:${input.sessionId}`),
      markEnded: async input => lifecycle.push(`ended:${input.sessionId}:${input.status}`),
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => sessions[sessionIndex++] as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000021",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    controller.setRotationProvider(async () => ({
      realtimeSessionId: "00000000-0000-0000-0000-000000000022",
      clientSecret: "ek_scripted-2",
      model: "model",
      voice: "voice",
      instructions: "server context after rotation"
    }));
    now = 50 * 60 * 1000;

    await controller.rotateIfIdle();

    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-000000000021");
    assert.equal(controller.status, "connected");
    assert.deepEqual(first.calls, []);
    assert.deepEqual(lifecycle, [
      "connected:00000000-0000-0000-0000-000000000021",
      "ended:00000000-0000-0000-0000-000000000022:failed"
    ]);
    assert.equal(lifecycle.some(item => item.includes("00000000-0000-0000-0000-000000000021") && item.includes("ended")), false);
  } finally {
    await controller.disconnect();
  }
});

test("rotation secret/bootstrap failure keeps the old session connected", async () => {
  const first = new FakeSession();
  let now = 0;
  const lifecycle: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-bootstrap-failure",
    {
      markConnected: async input => lifecycle.push(`connected:${input.sessionId}`),
      markEnded: async input => lifecycle.push(`ended:${input.sessionId}:${input.status}`),
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => first as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000061",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    controller.setRotationProvider(async () => {
      throw new Error("client secret bootstrap unavailable");
    });
    now = 50 * 60 * 1000;

    await controller.rotateIfIdle();

    assert.equal(controller.status, "connected");
    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-000000000061");
    assert.deepEqual(first.calls, []);
    assert.deepEqual(lifecycle, ["connected:00000000-0000-0000-0000-000000000061"]);
  } finally {
    await controller.disconnect();
  }
});

test("rotation provider failure keeps the active wake turn fail-closed", async () => {
  const first = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let rejectProvider: ((reason: Error) => void) | undefined;
  let providerStarted: (() => void) | undefined;
  const providerStartedPromise = new Promise<void>(resolve => {
    providerStarted = resolve;
  });
  let now = 0;
  const controller = new DesktopRealtimeController(
    "conversation-rotation-provider-failure",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => first as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000094",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    controller.setRotationProvider(() => new Promise((_, reject) => {
      rejectProvider = reject;
      providerStarted?.();
    }));
    now = 50 * 60 * 1000;

    const rotating = controller.rotateIfIdle();
    let timeoutId: NodeJS.Timeout | undefined;
    const providerTimeout = new Promise<never>((_, reject) => {
      timeoutId = setTimeout(() => {
        reject(new Error("rotation provider was not called within the bounded test window"));
      }, 250);
    });
    try {
      await Promise.race([providerStartedPromise, providerTimeout]);
    } finally {
      if (timeoutId) {
        clearTimeout(timeoutId);
      }
    }

    assert.ok(rejectProvider);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
    rejectProvider(new Error("client secret bootstrap unavailable"));
    await rotating;

    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("idle rotation is single-flight while the next client secret is pending", async () => {
  const first = new FakeSession();
  let providerCalls = 0;
  let providerStarted!: () => void;
  const providerStartedPromise = new Promise<void>(resolve => { providerStarted = resolve; });
  let releaseProvider!: () => void;
  const providerGate = new Promise<void>(resolve => { releaseProvider = resolve; });
  let now = 0;
  const controller = new DesktopRealtimeController(
    "conversation-rotation-single-flight",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => first as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000096",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    controller.setRotationProvider(async () => {
      providerCalls++;
      providerStarted();
      await providerGate;
      return {
        realtimeSessionId: "00000000-0000-0000-0000-000000000097",
        clientSecret: "ek_scripted-2",
        model: "model",
        voice: "voice",
        instructions: "server context after rotation"
      };
    });
    now = 50 * 60 * 1000;

    const firstRotation = controller.rotateIfIdle();
    await providerStartedPromise;
    const secondRotation = controller.rotateIfIdle();
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(providerCalls, 1);
    releaseProvider();
    await Promise.all([firstRotation, secondRotation]);
  } finally {
    await controller.disconnect();
  }
});

test("conversation disconnect invalidates a pending rotation before it can activate", async () => {
  const first = new FakeSession();
  let providerStarted!: () => void;
  const providerStartedPromise = new Promise<void>(resolve => { providerStarted = resolve; });
  let releaseProvider!: () => void;
  const providerGate = new Promise<void>(resolve => { releaseProvider = resolve; });
  let sessionFactoryCalls = 0;
  let now = 0;
  const lifecycle: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-rotation-invalidation",
    {
      markConnected: async input => { lifecycle.push(`connected:${input.sessionId}`); },
      markEnded: async input => { lifecycle.push(`ended:${input.sessionId}:${input.status}`); },
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => {
      sessionFactoryCalls++;
      if (sessionFactoryCalls > 1) {
        throw new Error("late rotation must not create a session");
      }
      return first as unknown as RealtimeSession;
    }
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000098",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    controller.setRotationProvider(async () => {
      providerStarted();
      await providerGate;
      return {
        realtimeSessionId: "00000000-0000-0000-0000-000000000099",
        clientSecret: "ek_scripted-2",
        model: "model",
        voice: "voice",
        instructions: "server context after rotation"
      };
    });
    now = 50 * 60 * 1000;

    const rotating = controller.rotateIfIdle();
    await providerStartedPromise;
    const disconnecting = controller.disconnect("conversation-switch");
    assert.equal(await disconnecting, true);
    releaseProvider();
    await rotating;

    assert.equal(sessionFactoryCalls, 1);
    assert.equal(controller.realtimeSessionId, undefined);
    assert.deepEqual(lifecycle, [
      "connected:00000000-0000-0000-0000-000000000098",
      "ended:00000000-0000-0000-0000-000000000098:disconnected"
    ]);
  } finally {
    releaseProvider();
    await controller.disconnect();
  }
});

test("rotation prepare failure does not restore an awake wake turn", async () => {
  const first = new FakeSession();
  const failedReplacement = new FakeSession(false, new Error("replacement unavailable"));
  const sessions = [first, failedReplacement];
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let sessionIndex = 0;
  let now = 0;
  const controller = new DesktopRealtimeController(
    "conversation-rotation-prepare-failure",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => sessions[sessionIndex++] as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000095",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    controller.setRotationProvider(async () => ({
      realtimeSessionId: "00000000-0000-0000-0000-000000000096",
      clientSecret: "ek_scripted-2",
      model: "model",
      voice: "voice",
      instructions: "server context after rotation"
    }));
    now = 50 * 60 * 1000;

    await controller.rotateIfIdle();

    assert.equal(controller.status, "connected");
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("disconnect persistence failure keeps the controller reachable for an explicit retry", async () => {
  const fakeSession = new FakeSession();
  let failPersistence = true;
  const ingestedEventIds: string[] = [];
  const attemptedBatchKeys: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-disconnect-retry",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async input => {
        attemptedBatchKeys.push(input.idempotencyKey);
        if (failPersistence) {
          throw new Error("persistence unavailable");
        }
        ingestedEventIds.push(...input.events.map(event => event.eventId));
      }
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000062",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    fakeSession.transport.emit("output_text_delta", { itemId: "retry-item", delta: "待重试", responseId: "response-1" });
    assert.equal(controller.persistenceRetryReason, undefined);

    assert.equal(await controller.disconnect("user-requested"), false);
    assert.equal(controller.status, "degraded");
    assert.equal(controller.persistenceRetryReason, "event-ingest");
    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-000000000062");
    assert.deepEqual(fakeSession.calls, []);

    failPersistence = false;
    assert.equal(await controller.retryPersistence(), true);
    assert.equal(controller.status, "connected");
    assert.equal(ingestedEventIds.length, 1);
    assert.equal(attemptedBatchKeys.length, 2);
    assert.equal(attemptedBatchKeys[0], attemptedBatchKeys[1]);
    assert.equal(controller.persistenceRetryReason, undefined);
    assert.equal(await controller.disconnect("user-requested"), true);
  } finally {
    failPersistence = false;
    await controller.disconnect();
  }
});

test("quit waits for an in-flight manual disconnect and concurrent disconnects share one terminal update", async () => {
  const fakeSession = new FakeSession();
  let releaseEnd!: () => void;
  const endGate = new Promise<void>(resolve => { releaseEnd = resolve; });
  let endCalls = 0;
  const endKeys: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-disconnect-shared-terminal",
    {
      markConnected: async () => undefined,
      markEnded: async input => {
        endCalls++;
        endKeys.push(input.idempotencyKey);
        await endGate;
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  await controller.connect({
    realtimeSessionId: "00000000-0000-0000-0000-000000000099",
    clientSecret: "ek_scripted",
    model: "model",
    voice: "voice",
    instructions: "server context"
  });

  const manualDisconnect = controller.disconnect("user-requested");
  await new Promise<void>(resolve => setImmediate(resolve));
  const quitDisconnect = controller.disconnect("desktop-quit");
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.equal(endCalls, 1);

  releaseEnd();
  assert.equal(await manualDisconnect, true);
  assert.equal(await quitDisconnect, true);
  assert.equal(endKeys.length, 1);
  assert.equal(controller.status, "disconnected");
});

test("a failed disconnect terminal keeps one idempotency key for retry and quit cannot claim completion", async () => {
  const fakeSession = new FakeSession();
  let failEnd = true;
  const endKeys: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-disconnect-terminal-retry",
    {
      markConnected: async () => undefined,
      markEnded: async input => {
        endKeys.push(input.idempotencyKey);
        if (failEnd) {
          throw new Error("terminal update unavailable");
        }
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  await controller.connect({
    realtimeSessionId: "00000000-0000-0000-0000-00000000009a",
    clientSecret: "ek_scripted",
    model: "model",
    voice: "voice",
    instructions: "server context"
  });

  const manualDisconnect = controller.disconnect("user-requested");
  const quitDisconnect = controller.disconnect("desktop-quit");
  assert.equal(await manualDisconnect, false);
  assert.equal(await quitDisconnect, false);
  assert.equal(endKeys.length, 1);
  assert.equal(controller.persistenceRetryReason, "session-end");

  failEnd = false;
  assert.equal(await controller.retryPersistence(), true);
  assert.equal(endKeys.length, 2);
  assert.equal(endKeys[0], endKeys[1]);
  assert.equal(controller.persistenceRetryReason, undefined);
});

test("disconnect fails closed before waiting for a persistence retry", async () => {
  const fakeSession = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let failPersistence = true;
  const controller = new DesktopRealtimeController(
    "conversation-disconnect-awake",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => {
        if (failPersistence) {
          throw new Error("persistence unavailable");
        }
      }
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000087",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    wakeWord.detect();
    fakeSession.transport.emit("output_text_delta", {
      itemId: "disconnect-item",
      delta: "待落库",
      responseId: "response-1"
    });

    assert.equal(await controller.disconnect("user-requested"), false);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    failPersistence = false;
    await controller.disconnect();
  }
});

test("spontaneous disconnect retains a failed terminal update for explicit retry", async () => {
  const fakeSession = new FakeSession();
  let failTerminalUpdate = true;
  const attemptedEndKeys: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-spontaneous-disconnect-retry",
    {
      markConnected: async () => undefined,
      markEnded: async input => {
        if (input.status === "failed") {
          attemptedEndKeys.push(input.idempotencyKey);
          if (failTerminalUpdate) {
            throw new Error("terminal update unavailable");
          }
        }
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000097",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });

    fakeSession.transport.emit("connection_change", "disconnected");
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(controller.status, "degraded");
    assert.equal(attemptedEndKeys.length, 1);
    assert.equal(controller.persistenceRetryReason, "session-end");

    failTerminalUpdate = false;
    assert.equal(await controller.retryPersistence(), true);
    assert.equal(attemptedEndKeys.length, 2);
    assert.equal(attemptedEndKeys[0], attemptedEndKeys[1]);
    assert.equal(controller.status, "disconnected");
    assert.equal(controller.persistenceRetryReason, undefined);
  } finally {
    failTerminalUpdate = false;
    await controller.disconnect();
  }
});

test("keeps event-ingest and session-end retry reasons independent", async () => {
  const fakeSession = new FakeSession();
  let failIngest = true;
  let failSessionEnd = true;
  let failedSessionEndAttempts = 0;
  const controller = new DesktopRealtimeController(
    "conversation-independent-persistence-reasons",
    {
      markConnected: async () => undefined,
      markEnded: async input => {
        if (input.status === "failed") {
          failedSessionEndAttempts++;
          if (failSessionEnd) {
            throw new Error("session end unavailable");
          }
        }
      },
      ingest: async () => {
        if (failIngest) {
          throw new Error("event ingest unavailable");
        }
      }
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000098",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    fakeSession.transport.emit("output_text_delta", {
      itemId: "independent-item",
      delta: "待落库",
      responseId: "response-1"
    });
    assert.equal(await controller.flushPendingPersistence(), false);
    assert.equal(controller.persistenceRetryReason, "event-ingest");

    fakeSession.transport.emit("connection_change", "disconnected");
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(failedSessionEndAttempts, 1);
    assert.equal(controller.persistenceRetryReason, "event-ingest");

    failIngest = false;
    assert.equal(await controller.retryPersistence(), false);
    assert.equal(controller.persistenceRetryReason, "session-end");

    failSessionEnd = false;
    assert.equal(await controller.retryPersistence(), true);
    assert.equal(controller.persistenceRetryReason, undefined);
  } finally {
    failIngest = false;
    failSessionEnd = false;
    await controller.disconnect();
  }
});

test("typed messages remain available while wake state is standby or error", async () => {
  const fakeSession = new FakeSession();
  const { stream } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const persisted: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-typed-wake-independent",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000098",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context",
      mediaStream: stream
    });
    await controller.sendTyped("standby typed", async text => persisted.push(text));

    wakeWord.fail();
    assert.equal(controller.wakeState, "error");
    await controller.sendTyped("error typed", async text => persisted.push(text));

    assert.deepEqual(persisted, ["standby typed", "error typed"]);
  } finally {
    await controller.disconnect();
  }
});

test("failed rotated lifecycle closes the old transport and retries with the same operation", async () => {
  const first = new FakeSession();
  const second = new FakeSession();
  const sessions = [first, second];
  const lifecycle: string[] = [];
  const rotatedEndKeys: string[] = [];
  let failRotatedEnd = true;
  let sessionIndex = 0;
  let now = 0;
  const controller = new DesktopRealtimeController(
    "conversation-rotation-end-retry",
    {
      markConnected: async input => lifecycle.push(`connected:${input.sessionId}`),
      markEnded: async input => {
        lifecycle.push(`ended:${input.sessionId}:${input.status}`);
        if (input.status === "rotated") {
          rotatedEndKeys.push(input.idempotencyKey);
        }
        if (input.status === "rotated" && failRotatedEnd) {
          throw new Error("lifecycle persistence unavailable");
        }
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => sessions[sessionIndex++] as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000071",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    controller.setRotationProvider(async () => ({
      realtimeSessionId: "00000000-0000-0000-0000-000000000072",
      clientSecret: "ek_scripted-2",
      model: "model",
      voice: "voice",
      instructions: "server context after rotation"
    }));
    now = 50 * 60 * 1000;

    await controller.rotateIfIdle();

    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-000000000072");
    assert.equal(controller.status, "connected");
    assert.deepEqual(first.calls, ["close"]);
    assert.deepEqual(second.calls, []);
    assert.equal(lifecycle.filter(item => item.includes(":rotated")).length, 1);
    assert.equal(controller.persistenceRetryReason, "session-end");

    failRotatedEnd = false;
    assert.equal(await controller.retryPersistence(), true);
    assert.equal(lifecycle.filter(item => item.includes(":rotated")).length, 2);
    assert.equal(rotatedEndKeys[0], rotatedEndKeys[1]);
    assert.equal(controller.persistenceRetryReason, undefined);
  } finally {
    failRotatedEnd = false;
    await controller.disconnect();
  }
});

test("retains terminal intents for every confirmed session when two terminal writes fail", async () => {
  const first = new FakeSession();
  const second = new FakeSession();
  const sessions = [first, second];
  const ended: Array<{
    sessionId: string;
    status: string;
    reason: string;
    idempotencyKey: string;
  }> = [];
  let failEnds = true;
  let sessionIndex = 0;
  let now = 0;
  const controller = new DesktopRealtimeController(
    "conversation-multiple-terminal-intents",
    {
      markConnected: async () => undefined,
      markEnded: async input => {
        ended.push({
          sessionId: input.sessionId,
          status: input.status,
          reason: input.reason,
          idempotencyKey: input.idempotencyKey
        });
        if (failEnds) {
          throw new Error("terminal write unavailable");
        }
      },
      ingest: async () => undefined
    },
    () => undefined,
    () => now,
    () => sessions[sessionIndex++] as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-0000000000a1",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    controller.setRotationProvider(async () => ({
      realtimeSessionId: "00000000-0000-0000-0000-0000000000a2",
      clientSecret: "ek_scripted-2",
      model: "model",
      voice: "voice",
      instructions: "server context after rotation"
    }));
    now = 50 * 60 * 1000;

    await controller.rotateIfIdle();
    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-0000000000a2");
    assert.equal(controller.persistenceRetryReason, "session-end");

    assert.equal(await controller.disconnect("desktop-quit"), false);
    assert.equal(controller.persistenceRetryReason, "session-end");
    assert.equal(ended.filter(input => input.sessionId === "00000000-0000-0000-0000-0000000000a1").length, 2);
    assert.equal(ended.filter(input => input.sessionId === "00000000-0000-0000-0000-0000000000a2").length, 1);

    failEnds = false;
    assert.equal(await controller.retryPersistence(), true);
    assert.equal(controller.persistenceRetryReason, undefined);
    assert.equal(controller.status, "disconnected");

    for (const sessionId of [
      "00000000-0000-0000-0000-0000000000a1",
      "00000000-0000-0000-0000-0000000000a2"
    ]) {
      const attempts = ended.filter(input => input.sessionId === sessionId);
      assert.equal(new Set(attempts.map(input => input.idempotencyKey)).size, 1);
      assert.equal(new Set(attempts.map(input => `${input.reason}:${input.status}`)).size, 1);
    }
  } finally {
    failEnds = false;
    await controller.disconnect();
  }
});

test("audio interruption persists only SDK-confirmed truncated history", async () => {
  const fakeSession = new FakeSession();
  const persisted: Array<{ status: string; text?: string }> = [];
  const controller = new DesktopRealtimeController(
    "conversation-interruption",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async input => {
        persisted.push(...input.events.map(event => ({ status: event.status, text: event.text })));
      }
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000031",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    fakeSession.transport.emit("audio_transcript_delta", {
      itemId: "assistant-item",
      delta: "未确认的增量",
      responseId: "response-1"
    });
    fakeSession.emit("audio_interrupted");
    await Promise.resolve();
    assert.equal(persisted.some(item => item.status === "interrupted"), false);

    fakeSession.history = [{
      itemId: "assistant-item",
      type: "message",
      role: "assistant",
      status: "incomplete",
      content: [{ type: "output_audio", transcript: "已确认的截断文本", audio: null }]
    }];
    fakeSession.emit("history_updated", fakeSession.history);
    await controller.flushPendingPersistence();

    assert.deepEqual(persisted, [{ status: "streaming", text: "未确认的增量" }, { status: "interrupted", text: "已确认的截断文本" }]);
  } finally {
    await controller.disconnect();
  }
});

test("buffers multiple realtime events into one bounded ingest batch", async () => {
  const fakeSession = new FakeSession();
  const ingests: NormalizedRealtimeEvent[][] = [];
  const controller = new DesktopRealtimeController(
    "conversation-batch",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async input => {
        ingests.push(input.events);
      }
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000041",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    fakeSession.transport.emit("output_text_delta", { itemId: "item-1", delta: "一", responseId: "response-1" });
    fakeSession.transport.emit("output_text_delta", { itemId: "item-1", delta: "二", responseId: "response-1" });

    assert.equal(await controller.flushPendingPersistence(), true);
    assert.equal(ingests.length, 1);
    assert.equal(ingests[0]!.length, 2);
    assert.notEqual(ingests[0]![0]!.eventId, ingests[0]![1]!.eventId);
  } finally {
    await controller.disconnect();
  }
});

test("flush drains events queued while an ingest request is resolving", async () => {
  const fakeSession = new FakeSession();
  const ingests: NormalizedRealtimeEvent[][] = [];
  let releaseFirstIngest: (() => void) | undefined;
  let firstIngest = true;
  const controller = new DesktopRealtimeController(
    "conversation-flush-race",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async input => {
        ingests.push(input.events);
        if (firstIngest) {
          firstIngest = false;
          await new Promise<void>(resolve => {
            releaseFirstIngest = resolve;
          });
        }
      }
    },
    () => undefined,
    () => 0,
    () => fakeSession as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000042",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    fakeSession.transport.emit("output_text_delta", { itemId: "item-1", delta: "一", responseId: "response-1" });
    const flush = controller.flushPendingPersistence();
    assert.ok(releaseFirstIngest);
    releaseFirstIngest();
    queueMicrotask(() => {
      fakeSession.transport.emit("output_text_delta", { itemId: "item-2", delta: "二", responseId: "response-1" });
    });

    assert.equal(await flush, true);
    assert.equal(ingests.length, 2);
    assert.equal(ingests[0]![0]!.externalItemId, "item-1");
    assert.equal(ingests[1]![0]!.externalItemId, "item-2");
  } finally {
    await controller.disconnect();
  }
});

test("persistence failure blocks rotation until the same event batch retries", async () => {
  const first = new FakeSession();
  const second = new FakeSession();
  const sessions = [first, second];
  const lifecycle: string[] = [];
  let sessionIndex = 0;
  let now = 0;
  let failPersistence = true;
  let rotationRequests = 0;
  const controller = new DesktopRealtimeController(
    "conversation-persistence-failure",
    {
      markConnected: async input => lifecycle.push(`connected:${input.sessionId}`),
      markEnded: async input => lifecycle.push(`ended:${input.sessionId}:${input.status}`),
      ingest: async input => {
        if (failPersistence) {
          throw new Error("persistence unavailable");
        }
        lifecycle.push(`ingest:${input.events.length}:${input.events[0]!.eventId}`);
      }
    },
    () => undefined,
    () => now,
    () => sessions[sessionIndex++] as unknown as RealtimeSession
  );

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-0000-0000-000000000051",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "server context"
    });
    first.transport.emit("output_text_delta", { itemId: "item-failure", delta: "待落库", responseId: "response-1" });
    first.transport.emit("audio_done");
    assert.equal(await controller.flushPendingPersistence(), false);
    assert.equal(controller.persistenceRetryReason, "event-ingest");

    controller.setRotationProvider(async () => {
      rotationRequests++;
      return {
        realtimeSessionId: "00000000-0000-0000-0000-000000000052",
        clientSecret: "ek_scripted-2",
        model: "model",
        voice: "voice",
        instructions: "server context"
      };
    });
    now = 50 * 60 * 1000;
    await controller.rotateIfIdle();
    assert.equal(rotationRequests, 0);
    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-000000000051");
    assert.equal(lifecycle.some(item => item.includes(":rotated")), false);

    failPersistence = false;
    await controller.rotateIfIdle();
    assert.equal(controller.persistenceRetryReason, undefined);
    assert.equal(rotationRequests, 1);
    assert.equal(controller.realtimeSessionId, "00000000-0000-0000-0000-000000000052");
    assert.equal(lifecycle.some(item => item.includes(":rotated")), true);
  } finally {
    failPersistence = false;
    await controller.disconnect();
  }
});

test("production microphone transcript goes to the backend once and playback transcripts stay out of history", async () => {
  const session = new FakeSession();
  const inputs: string[] = [];
  const ingested: unknown[] = [];
  const controller = new DesktopRealtimeController("conversation", {
    markConnected: async () => undefined, markEnded: async () => undefined,
    ingest: async input => { ingested.push(input); },
    voiceTurns: {
      submit: async input => {
        inputs.push(input.text);
        return { turnId: "00000000-0000-4000-8000-000000000001", status: "completed",
          acknowledgement: null, assistantText: "没有新邮件" };
      },
      get: assert.fail, changed: () => undefined, error: assert.fail
    }
  }, () => undefined, undefined, agent => {
    assert.equal(agent.tools.length, 0);
    return session as unknown as RealtimeSession;
  });
  try {
    await controller.connect({ realtimeSessionId: "00000000-0000-4000-8000-000000000012",
      clientSecret: "scripted", model: "test", voice: "voice", instructions: "context" });
    const event = { type: "conversation.item.input_audio_transcription.completed", item_id: "input", transcript: "帮我看看新邮件" };
    session.transport.emit("*", event);
    session.transport.emit("*", event);
    await new Promise<void>(r => setImmediate(r));
    session.transport.emit("audio_transcript_delta", { itemId: "speech", delta: "朗读文字" });
    session.transport.emit("turn_done", { response: { output: [{ id: "speech" }] } });
    await controller.flushPendingPersistence();
    assert.deepEqual(inputs, ["帮我看看新邮件"]);
    assert.deepEqual(ingested, []);
    assert.equal(session.transport.sentEvents.length, 1);
    // A legacy backend omits spokenText. The desktop must not send its email result to Realtime.
    assert.match(JSON.stringify(session.transport.sentEvents[0]), /回复已发到当前对话/);
    assert.doesNotMatch(JSON.stringify(session.transport.sentEvents), /没有新邮件/);
  } finally {
    await controller.disconnect();
  }
});

test("wake noise transcript like Eh. while user starts speaking keeps mic open and submits the real task", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const inputs: string[] = [];
  let now = 1_000;
  const controller = new DesktopRealtimeController(
    "conversation-wake-eh-repro",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined,
      voiceTurns: {
        submit: async input => {
          inputs.push(input.text);
          return {
            turnId: "00000000-0000-4000-8000-000000000101",
            status: "accepted",
            acknowledgement: "好的，我帮你查一下邮件。",
            assistantText: null
          };
        },
        get: async () => ({
          turnId: "00000000-0000-4000-8000-000000000101",
          status: "completed",
          acknowledgement: "好的，我帮你查一下邮件。",
          assistantText: "已为你查看。",
          spokenText: "任务已完成，结果已发到当前对话。"
        }),
        changed: () => undefined,
        error: assert.fail
      }
    },
    () => undefined,
    () => now,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000102",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);

    now += 100;
    session.transport.emit("*", { type: "input_audio_buffer.speech_started", item_id: "item-1" });
    now += 200;
    session.transport.emit("*", { type: "input_audio_buffer.speech_stopped", item_id: "item-1" });
    now += 300;
    session.transport.emit("*", { type: "input_audio_buffer.speech_started", item_id: "item-2" });
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "item-1",
      transcript: "Eh."
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.deepEqual(inputs, []);
    assert.equal(session.transport.sentEvents.length, 0);
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);

    now += 1_000;
    session.transport.emit("*", { type: "input_audio_buffer.speech_stopped", item_id: "item-2" });
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "item-2",
      transcript: "帮我看看今天有没有新邮件"
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.deepEqual(inputs, ["帮我看看今天有没有新邮件"]);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
    assert.equal(session.transport.sentEvents.length, 1);
    assert.match(JSON.stringify(session.transport.sentEvents[0]), /好的，我帮你查一下邮件。/);
  } finally {
    await controller.disconnect();
  }
});

test("post-wake echo of 我在 within 1500ms is ignored without muting the mic", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const inputs: string[] = [];
  let now = 5_000;
  const controller = new DesktopRealtimeController(
    "conversation-wake-echo",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined,
      voiceTurns: {
        submit: async input => {
          inputs.push(input.text);
          return {
            turnId: "00000000-0000-4000-8000-000000000103",
            status: "completed",
            acknowledgement: "收到",
            assistantText: "好的"
          };
        },
        get: assert.fail,
        changed: () => undefined,
        error: assert.fail
      }
    },
    () => undefined,
    () => now,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000104",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    now += 200;
    session.transport.emit("*", { type: "input_audio_buffer.speech_started", item_id: "echo-item" });
    now += 300;
    session.transport.emit("*", { type: "input_audio_buffer.speech_stopped", item_id: "echo-item" });
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "echo-item",
      transcript: "我在。"
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.deepEqual(inputs, []);
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);

    now += 2_000;
    session.transport.emit("*", { type: "input_audio_buffer.speech_started", item_id: "real-item" });
    session.transport.emit("*", { type: "input_audio_buffer.speech_stopped", item_id: "real-item" });
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "real-item",
      transcript: "打开设置"
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.deepEqual(inputs, ["打开设置"]);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("overlapping valid speech keeps mic awake until the newer speech item finishes", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const inputs: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-overlapping-speech",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined,
      voiceTurns: {
        submit: async input => {
          inputs.push(input.text);
          return {
            turnId: `00000000-0000-4000-8000-00000000020${inputs.length}`,
            status: "completed",
            acknowledgement: "收到",
            assistantText: "好的"
          };
        },
        get: assert.fail,
        changed: () => undefined,
        error: assert.fail
      }
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000105",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    session.transport.emit("*", { type: "input_audio_buffer.speech_started", item_id: "item-1" });
    session.transport.emit("*", { type: "input_audio_buffer.speech_stopped", item_id: "item-1" });
    session.transport.emit("*", { type: "input_audio_buffer.speech_started", item_id: "item-2" });
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "item-1",
      transcript: "帮我看看"
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.deepEqual(inputs, ["帮我看看"]);
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);

    session.transport.emit("*", { type: "input_audio_buffer.speech_stopped", item_id: "item-2" });
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "item-2",
      transcript: "今天的未读邮件"
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.deepEqual(inputs, ["帮我看看", "今天的未读邮件"]);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("empty transcript while awake does not mute the microphone", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-empty-transcript-awake",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined,
      voiceTurns: {
        submit: () => assert.fail(),
        get: () => assert.fail(),
        changed: () => undefined,
        error: () => assert.fail()
      }
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000106",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "empty-item",
      transcript: ""
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("queued playback stays paused while wake acknowledgement and awake listening are active", async () => {
  const session = new FakeSession();
  const { stream } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  let resolveAck: (() => void) | undefined;
  let resolveGetCalled: (() => void) | undefined;
  const getCalled = new Promise<void>(resolve => {
    resolveGetCalled = resolve;
  });
  let resolveDelayedGet: ((value: unknown) => void) | undefined;
  let turnCount = 0;
  const controller = new DesktopRealtimeController(
    "conversation-playback-paused-on-wake",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined,
      voiceTurns: {
        submit: async () => {
          turnCount++;
          if (turnCount === 1) {
            return {
              turnId: "00000000-0000-4000-8000-000000000301",
              status: "accepted",
              acknowledgement: "收到",
              assistantText: null
            };
          }
          return {
            turnId: "00000000-0000-4000-8000-000000000302",
            status: "completed",
            acknowledgement: null,
            assistantText: "第二轮结果",
            spokenText: "第二轮已完成"
          };
        },
        get: () => {
          resolveGetCalled?.();
          return new Promise(resolve => {
            resolveDelayedGet = resolve;
          });
        },
        changed: () => undefined,
        error: assert.fail
      }
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer({
    play: () => new Promise<void>(resolve => {
      resolveAck = resolve;
    })
  });
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000107",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    resolveAck?.();
    await new Promise<void>(resolve => setImmediate(resolve));

    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "turn-1",
      transcript: "帮我查一下"
    });
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(session.transport.sentEvents.length, 1);
    const first = session.transport.sentEvents[0] as { response: { metadata: { jarvis_playback: string } } };
    session.transport.emit("*", { type: "response.created", response: { id: "ack-1", metadata: first.response.metadata } });
    session.transport.emit("*", { type: "output_audio_buffer.stopped", response_id: "ack-1" });

    wakeWord.detect();
    await getCalled;
    resolveDelayedGet?.({
      turnId: "00000000-0000-4000-8000-000000000301",
      status: "completed",
      acknowledgement: "收到",
      assistantText: "第一轮结果",
      spokenText: "第一轮已完成"
    });
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(session.transport.sentEvents.length, 1);

    resolveAck?.();
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(controller.wakeState, "awake");
    assert.equal(session.transport.sentEvents.length, 1);

    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "turn-2",
      transcript: "继续"
    });
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(controller.wakeState, "standby");
    assert.equal(session.transport.sentEvents.length, 2);
    assert.match(JSON.stringify(session.transport.sentEvents[1]), /第一轮已完成/);
  } finally {
    await controller.disconnect();
  }
});

test("realtime wake acknowledgement plays 我在 out-of-band and opens mic after output_audio_buffer.stopped and settle delay", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-realtime-wake-ack",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer(
    controller.createRealtimeWakeAcknowledgementPlayer({ timeoutMs: 500, postSpeechDelayMs: 30 })
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000401",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
    assert.equal(session.transport.sentEvents.length, 1);

    const ackEvent = session.transport.sentEvents[0] as {
      type: string;
      event_id: string;
      response: {
        conversation: string;
        output_modalities: string[];
        tools: unknown[];
        tool_choice: string;
        metadata: { jarvis_wake_ack: string };
        input: Array<{ content: Array<{ text: string }> }>;
      };
    };
    assert.equal(ackEvent.type, "response.create");
    assert.equal(ackEvent.response.conversation, "none");
    assert.deepEqual(ackEvent.response.output_modalities, ["audio"]);
    assert.deepEqual(ackEvent.response.tools, []);
    assert.equal(ackEvent.response.tool_choice, "none");
    assert.equal(ackEvent.response.metadata.jarvis_wake_ack, ackEvent.event_id);
    assert.equal(ackEvent.response.input[0]?.content[0]?.text, "我在");

    session.transport.emit("*", {
      type: "response.created",
      response: { id: "wake-ack-resp-1", metadata: ackEvent.response.metadata }
    });
    session.transport.emit("*", {
      type: "output_audio_buffer.stopped",
      response_id: "wake-ack-resp-1"
    });
    await new Promise(resolve => setTimeout(resolve, 10));
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);

    await new Promise(resolve => setTimeout(resolve, 35));
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("realtime wake acknowledgement error does not degrade session and still opens mic", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const statuses: string[] = [];
  const controller = new DesktopRealtimeController(
    "conversation-realtime-wake-ack-error",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    status => statuses.push(status),
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer(
    controller.createRealtimeWakeAcknowledgementPlayer({ timeoutMs: 500, postSpeechDelayMs: 0 })
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000402",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    const ackEvent = session.transport.sentEvents[0] as { event_id: string };
    session.transport.emit("error", { error: { event_id: ackEvent.event_id, message: "transient" } });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(controller.status, "connected");
    assert.equal(statuses.includes("degraded"), false);
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("realtime wake acknowledgement interrupts active voiceTurns playback before sending 我在", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-realtime-wake-ack-pre-interrupt",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined,
      voiceTurns: {
        submit: async () => ({
          turnId: "00000000-0000-4000-8000-000000000403",
          status: "accepted",
          acknowledgement: "好的，我帮你查一下邮件。",
          assistantText: null
        }),
        get: () => new Promise(() => undefined),
        changed: () => undefined,
        error: () => assert.fail()
      }
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer(
    controller.createRealtimeWakeAcknowledgementPlayer({ timeoutMs: 500, postSpeechDelayMs: 0 })
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000404",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "prior-turn",
      transcript: "查一下"
    });
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(session.transport.sentEvents.length, 1);

    wakeWord.detect();
    assert.equal(session.calls.includes("interrupt"), true);
    assert.equal(session.transport.sentEvents.length, 2);
    const ackEvent = session.transport.sentEvents[1] as { event_id: string; response: { metadata: { jarvis_wake_ack: string } } };
    assert.equal(ackEvent.response.metadata.jarvis_wake_ack, ackEvent.event_id);

    session.transport.emit("*", {
      type: "response.created",
      response: { id: "wake-ack-resp-2", metadata: ackEvent.response.metadata }
    });
    session.transport.emit("*", {
      type: "output_audio_buffer.stopped",
      response_id: "wake-ack-resp-2"
    });
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("realtime wake acknowledgement cancels cleanly when interrupted mid-playback", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-realtime-wake-ack-cancel",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer(
    controller.createRealtimeWakeAcknowledgementPlayer({ timeoutMs: 500, postSpeechDelayMs: 0 })
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000405",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    const ackEvent = session.transport.sentEvents[0] as { response: { metadata: { jarvis_wake_ack: string } } };
    session.transport.emit("*", {
      type: "response.created",
      response: { id: "wake-ack-resp-3", metadata: ackEvent.response.metadata }
    });

    controller.interrupt();
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(session.calls.includes("interrupt"), true);
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
  } finally {
    await controller.disconnect();
  }
});

test("realtime wake acknowledgement resolves after timeoutMs if output_audio_buffer.stopped never arrives", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-realtime-wake-ack-timeout",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeAcknowledgementPlayer(
    controller.createRealtimeWakeAcknowledgementPlayer({ timeoutMs: 25, postSpeechDelayMs: 0 })
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000406",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);

    await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(controller.wakeState, "awake");
    assert.equal(track.enabled, true);
  } finally {
    await controller.disconnect();
  }
});

test("pure conversation voice turn without acknowledgement plays only the reply", async () => {
  const session = new FakeSession();
  const { stream, track } = fakeMediaStream();
  const wakeWord = fakeWakeWordDetector();
  const controller = new DesktopRealtimeController(
    "conversation-pure-dialogue-turn",
    {
      markConnected: async () => undefined,
      markEnded: async () => undefined,
      ingest: async () => undefined,
      voiceTurns: {
        submit: async () => ({
          turnId: "00000000-0000-4000-8000-000000000407",
          status: "completed",
          acknowledgement: null,
          assistantText: "我可以帮你查邮件、安排后台任务。",
          spokenText: "我可以帮你查邮件、安排后台任务。"
        }),
        get: () => assert.fail(),
        changed: () => undefined,
        error: () => assert.fail()
      }
    },
    () => undefined,
    undefined,
    () => session as unknown as RealtimeSession,
    () => new FakeTransport() as never
  );
  controller.setWakeWordDetector(wakeWord.detector);

  try {
    await controller.connect({
      realtimeSessionId: "00000000-0000-4000-8000-000000000408",
      clientSecret: "ek_scripted",
      model: "model",
      voice: "voice",
      instructions: "context",
      mediaStream: stream
    });

    wakeWord.detect();
    session.transport.emit("*", {
      type: "conversation.item.input_audio_transcription.completed",
      item_id: "dialogue-turn",
      transcript: "你能帮我做什么"
    });
    await new Promise<void>(resolve => setImmediate(resolve));

    assert.equal(controller.wakeState, "standby");
    assert.equal(track.enabled, false);
    assert.equal(session.transport.sentEvents.length, 1);
    assert.match(JSON.stringify(session.transport.sentEvents[0]), /我可以帮你查邮件、安排后台任务。/);
  } finally {
    await controller.disconnect();
  }
});
