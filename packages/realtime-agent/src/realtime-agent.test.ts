import { strict as assert } from "node:assert";
import { test } from "node:test";
import { ScriptedRealtimeTransport } from "@openai/agents-realtime/testing";
import { RealtimeSession } from "@openai/agents-realtime";
import {
  REALTIME_ROTATION_AFTER_MS,
  SessionRotationStateMachine,
  createRealtimeAgent,
  createTextOnlyResponseEvent,
  createRealtimeToolIdempotencyKey,
  type RealtimeTaskBackend,
  realtimeToolNames,
  sendTypedMessage
} from "./index.js";

test("keeps the Phase 0 realtime tool surface bounded", () => {
  assert.deepEqual(realtimeToolNames, ["delegate_task", "get_task_status", "cancel_task", "remember_fact"]);
});

test("creates a text-only response event", () => {
  assert.deepEqual(createTextOnlyResponseEvent(), {
    type: "response.create",
    response: { output_modalities: ["text"] }
  });
});

test("passes the complete backend context into the SDK session instructions", async () => {
  const instructions = "fixed safety\n[User preferences]\n喜欢简洁\n[Recent conversation]\nuser: 保留上下文";
  const agent = createRealtimeAgent(instructions, "alloy");
  const session = new RealtimeSession(agent, {
    transport: new ScriptedRealtimeTransport(),
    model: "gpt-4o-realtime-preview"
  });

  const config = await session.getInitialSessionConfig();

  assert.equal(config.instructions, instructions);
});

test("persists each typed turn and selects delegate_task only for explicit /task commands on that session", async () => {
  const transport = new ScriptedRealtimeTransport();
  const session = new RealtimeSession(createRealtimeAgent("test instructions"), {
    transport,
    model: "gpt-4o-realtime-preview"
  });
  const taskChoice = { type: "function", name: "delegate_task" };
  const turns = [
    { text: "/task 检查第一个文件", choice: taskChoice },
    { text: "/task 检查第二个文件", choice: taskChoice },
    { text: "继续分析" },
    { text: "/tasks list" },
    { text: "如何使用 /task 检查文件" },
    { text: "/task" }
  ];
  for (const { text, choice } of turns) {
    const before = transport.calls.length;
    let persisted: string | undefined;
    await transport.runScenario({
      exercise: () => sendTypedMessage(session, ` ${text} `, async saved => {
        persisted = saved;
        assert.equal(transport.calls.length, before);
      }),
      scenario: async ({ expectCall }) => {
        await expectCall("interrupt");
        const { event: item } = await expectCall("sendEvent");
        assert.deepEqual(item, {
          type: "conversation.item.create",
          item: { type: "message", role: "user", content: [{ type: "input_text", text }] }
        });
        const { event: response } = await expectCall("sendEvent");
        assert.deepEqual(response, {
          type: "response.create",
          response: { output_modalities: ["text"], ...(choice && { tool_choice: choice }) }
        });
      }
    });
    assert.equal(persisted, text);
  }
  const beforeFailure = transport.calls.length;
  await assert.rejects(() => sendTypedMessage(session, "/task 保存失败", async () => {
    throw new Error("persist failed");
  }), /persist failed/);
  assert.equal(transport.calls.length, beforeFailure);
  transport.assertComplete();
});

test("rotation only becomes consumable at an idle boundary", () => {
  const rotation = new SessionRotationStateMachine(50 * 60 * 1000);
  rotation.connected(0);
  rotation.setAssistantSpeaking(true, 50 * 60 * 1000);
  assert.equal(rotation.tick(50 * 60 * 1000), "rotation-ready");
  assert.equal(rotation.canRotate(), false);
  rotation.setAssistantSpeaking(false, 50 * 60 * 1000 + 1);
  assert.equal(rotation.canRotate(), true);
  assert.equal(rotation.consumeRotation(), true);
});

test("the default rotation interval remains exactly fifty minutes", () => {
  const rotation = new SessionRotationStateMachine();
  rotation.connected(0);
  assert.equal(rotation.tick(REALTIME_ROTATION_AFTER_MS - 1), "active");
  assert.equal(rotation.tick(REALTIME_ROTATION_AFTER_MS), "rotation-ready");
});

test("routes a real SDK function call through the injected backend with a stable bounded key", async () => {
  const transport = new ScriptedRealtimeTransport();
  const keys: string[] = [];
  const backend: RealtimeTaskBackend = {
    delegateTask: async (_input, idempotencyKey) => {
      keys.push(idempotencyKey);
      return { accepted: true, taskId: "00000000-0000-0000-0000-000000000099", status: "queued" };
    },
    getTaskStatus: async () => ({ status: "queued" }),
    cancelTask: async () => ({ accepted: true, status: "cancellationRequested" }),
    rememberFact: async () => ({ saved: true, memoryId: "memory-1" })
  };
  const session = new RealtimeSession(
    createRealtimeAgent("test instructions", undefined, {
      backend,
      sessionScope: "realtime-session-123"
    }),
    { transport, model: "gpt-4o-realtime-preview" }
  );
  await transport.runScenario({
    scenario: async ({ expectCall }) => {
      await expectCall("connect");
      const output = expectCall("sendFunctionCallOutput", call => {
        assert.equal(call.toolCall.callId, "call-123");
        assert.match(call.output, /taskId/);
      });
      await output;
    },
    exercise: async () => {
      await session.connect({ apiKey: "ek_scripted", model: "gpt-4o-realtime-preview" });
      transport.emit("turn_started", {
        type: "response_started",
        providerData: { response: { id: "response-123" } }
      });
      transport.emit("function_call", {
        type: "function_call",
        name: "delegate_task",
        callId: "call-123",
        arguments: JSON.stringify({
          goal: "分析报表",
          expectedOutput: null,
          requiredCapabilities: ["deepReasoning"],
          preferredDeviceId: null,
          sourceMessageIds: [],
          attachmentRefs: [],
          capabilityEnvelope: null
        }),
        responseId: "response-123"
      });
      await new Promise(resolve => setImmediate(resolve));
    }
  });

  assert.equal(keys.length, 1);
  assert.equal(keys[0], "realtime-session-123:delegate_task:call-123");
  assert.ok(keys[0].length <= 200);
  transport.assertComplete();
});

test("routes delegate, status, and cancel through the real SDK function-call pipeline", async () => {
  const transport = new ScriptedRealtimeTransport();
  const calls: string[] = [];
  const taskId = "00000000-0000-7000-8000-000000000099";
  const backend: RealtimeTaskBackend = {
    delegateTask: async (input, idempotencyKey) => {
      calls.push(`delegate:${idempotencyKey}`);
      assert.equal(input.goal, "分析报表");
      return { accepted: true, taskId, status: "queued" };
    },
    getTaskStatus: async (input, idempotencyKey) => {
      calls.push(`status:${idempotencyKey}`);
      assert.equal(input.taskId, taskId);
      return { taskId, status: "running", progressSummary: "执行中", requiresUserAction: false };
    },
    cancelTask: async (input, idempotencyKey) => {
      calls.push(`cancel:${idempotencyKey}`);
      assert.equal(input.taskId, taskId);
      return { accepted: true, status: "cancellationRequested" };
    },
    rememberFact: async (input, idempotencyKey) => {
      calls.push(`remember:${idempotencyKey}`);
      assert.equal(input.key, "communication.responseLength");
      return { saved: true, memoryId: "memory-1" };
    }
  };
  const session = new RealtimeSession(
    createRealtimeAgent("test instructions", undefined, {
      backend,
      sessionScope: "0198b0a1-0000-7000-8000-000000000001"
    }),
    { transport, model: "gpt-4o-realtime-preview" }
  );
  const functionCalls = [
    {
      name: "delegate_task",
      callId: "call-delegate",
      responseId: "response-delegate",
      args: {
        goal: "分析报表",
        expectedOutput: null,
        requiredCapabilities: ["deepReasoning"],
        preferredDeviceId: null,
        sourceMessageIds: [],
        attachmentRefs: [],
        capabilityEnvelope: null
      },
      output: { accepted: true, taskId, status: "queued" }
    },
    {
      name: "get_task_status",
      callId: "call-status",
      responseId: "response-status",
      args: { taskId },
      output: { taskId, status: "running", progressSummary: "执行中", requiresUserAction: false }
    },
    {
      name: "cancel_task",
      callId: "call-cancel",
      responseId: "response-cancel",
      args: { taskId },
      output: { accepted: true, status: "cancellationRequested" }
    }
  ] as const;

  await transport.runScenario({
    scenario: async ({ expectCall }) => {
      await expectCall("connect");
      for (const functionCall of functionCalls) {
        const output = expectCall("sendFunctionCallOutput", call => {
          assert.equal(call.toolCall.callId, functionCall.callId);
          assert.deepEqual(JSON.parse(call.output), functionCall.output);
        });
        await output;
      }
    },
    exercise: async () => {
      await session.connect({ apiKey: "ek_scripted", model: "gpt-4o-realtime-preview" });
      for (const functionCall of functionCalls) {
        transport.emit("turn_started", {
          type: "response_started",
          providerData: { response: { id: functionCall.responseId } }
        });
        transport.emit("function_call", {
          type: "function_call",
          name: functionCall.name,
          callId: functionCall.callId,
          arguments: JSON.stringify(functionCall.args),
          responseId: functionCall.responseId
        });
        await new Promise(resolve => setImmediate(resolve));
      }
    }
  });

  assert.equal(calls.length, 3);
  assert.deepEqual(calls.map(call => call.split(":")[0]), ["delegate", "status", "cancel"]);
  transport.assertComplete();
});

test("replaying a function call uses one backend write and returns the cached output", async () => {
  const transport = new ScriptedRealtimeTransport();
  const outputs: unknown[] = [];
  let backendCalls = 0;
  const result = { accepted: true, taskId: "00000000-0000-7000-8000-000000000099", status: "queued" };
  const session = new RealtimeSession(
    createRealtimeAgent("test instructions", undefined, {
      backend: {
        delegateTask: async () => {
          backendCalls++;
          return result;
        },
        getTaskStatus: async () => ({ status: "queued" }),
        cancelTask: async () => ({ accepted: true, status: "cancellationRequested" }),
        rememberFact: async () => ({ saved: true, memoryId: "memory-1" })
      },
      sessionScope: "0198b0a1-0000-7000-8000-000000000002"
    }),
    { transport, model: "gpt-4o-realtime-preview" }
  );
  const args = {
    goal: "分析报表",
    expectedOutput: null,
    requiredCapabilities: ["deepReasoning"],
    preferredDeviceId: null,
    sourceMessageIds: [],
    attachmentRefs: [],
    capabilityEnvelope: null
  };

  await transport.runScenario({
    scenario: async ({ expectCall }) => {
      await expectCall("connect");
      for (let index = 0; index < 2; index++) {
        const output = expectCall("sendFunctionCallOutput", call => {
          outputs.push(JSON.parse(call.output));
          assert.equal(call.toolCall.callId, "call-replay");
        });
        await output;
      }
    },
    exercise: async () => {
      await session.connect({ apiKey: "ek_scripted", model: "gpt-4o-realtime-preview" });
      for (const responseId of ["response-replay-1", "response-replay-2"]) {
        transport.emit("turn_started", {
          type: "response_started",
          providerData: { response: { id: responseId } }
        });
        transport.emit("function_call", {
          type: "function_call",
          name: "delegate_task",
          callId: "call-replay",
          arguments: JSON.stringify(args),
          responseId
        });
        await new Promise(resolve => setImmediate(resolve));
      }
    }
  });

  assert.equal(backendCalls, 1);
  assert.deepEqual(outputs, [result, result]);
  transport.assertComplete();
});

test("routes remember_fact through the authenticated backend and replays by call id", async () => {
  const transport = new ScriptedRealtimeTransport();
  let backendCalls = 0;
  const session = new RealtimeSession(
    createRealtimeAgent("test instructions", undefined, {
      backend: {
        delegateTask: async () => ({ accepted: true }),
        getTaskStatus: async () => ({ status: "queued" }),
        cancelTask: async () => ({ accepted: true, status: "cancelled" }),
        rememberFact: async (input, idempotencyKey) => {
          backendCalls++;
          assert.match(idempotencyKey, /remember_fact:call-remember-fact/);
          assert.equal(input.key, "communication.responseLength");
          return { saved: true, memoryId: "memory-remember-1" };
        }
      },
      sessionScope: "remember-session"
    }),
    { transport, model: "gpt-4o-realtime-preview" }
  );

  await transport.runScenario({
    scenario: async ({ expectCall }) => {
      await expectCall("connect");
      const output = expectCall("sendFunctionCallOutput", call => {
        assert.deepEqual(JSON.parse(call.output), { saved: true, memoryId: "memory-remember-1" });
      });
      await output;
      const replay = expectCall("sendFunctionCallOutput", call => {
        assert.deepEqual(JSON.parse(call.output), { saved: true, memoryId: "memory-remember-1" });
      });
      await replay;
    },
    exercise: async () => {
      await session.connect({ apiKey: "ek_scripted", model: "gpt-4o-realtime-preview" });
      transport.emit("turn_started", {
        type: "response_started",
        providerData: { response: { id: "response-remember-fact" } }
      });
      transport.emit("function_call", {
        type: "function_call",
        name: "remember_fact",
        callId: "call-remember-fact",
        arguments: JSON.stringify({
          key: "communication.responseLength",
          value: "prefer concise answers",
          sourceMessageId: "00000000-0000-7000-8000-000000000099",
          sensitive: false
        }),
        responseId: "response-remember-fact"
      });
      transport.emit("function_call", {
        type: "function_call",
        name: "remember_fact",
        callId: "call-remember-fact",
        arguments: JSON.stringify({
          key: "communication.responseLength",
          value: "prefer concise answers",
          sourceMessageId: "00000000-0000-7000-8000-000000000099",
          sensitive: false
        }),
        responseId: "response-remember-fact"
      });
      await new Promise(resolve => setImmediate(resolve));
    }
  });

  assert.equal(backendCalls, 1);
  transport.assertComplete();
});

test("returns a safe backend-error output when a Realtime backend fails", async () => {
  const transport = new ScriptedRealtimeTransport();
  const session = new RealtimeSession(
    createRealtimeAgent("test instructions", undefined, {
      backend: {
        delegateTask: async () => ({ accepted: true }),
        getTaskStatus: async () => {
          throw new Error("database credentials must not escape");
        },
        cancelTask: async () => ({ accepted: true, status: "cancelled" }),
        rememberFact: async () => ({ saved: true, memoryId: "memory-1" })
      },
      sessionScope: "0198b0a1-0000-7000-8000-000000000003"
    }),
    { transport, model: "gpt-4o-realtime-preview" }
  );

  await transport.runScenario({
    scenario: async ({ expectCall }) => {
      await expectCall("connect");
      const output = expectCall("sendFunctionCallOutput", call => {
        assert.deepEqual(JSON.parse(call.output), {
          available: false,
          code: "backend-error",
          tool: "get_task_status",
          message: "The authenticated backend could not complete this tool call."
        });
      });
      await output;
    },
    exercise: async () => {
      await session.connect({ apiKey: "ek_scripted", model: "gpt-4o-realtime-preview" });
      transport.emit("turn_started", {
        type: "response_started",
        providerData: { response: { id: "response-failure" } }
      });
      transport.emit("function_call", {
        type: "function_call",
        name: "get_task_status",
        callId: "call-failure",
        arguments: JSON.stringify({ taskId: "00000000-0000-7000-8000-000000000099" }),
        responseId: "response-failure"
      });
      await new Promise(resolve => setImmediate(resolve));
    }
  });

  transport.assertComplete();
});

test("keeps idempotency keys bounded and separates call ids for a production UUID scope", () => {
  const productionScope = "0198b0a1-0000-7000-8000-000000000004";
  const first = createRealtimeToolIdempotencyKey(productionScope, "delegate_task", "call-a");
  const second = createRealtimeToolIdempotencyKey(productionScope, "delegate_task", "call-b");
  const long = createRealtimeToolIdempotencyKey("scope-".repeat(100), "cancel_task", "call-".repeat(100));

  assert.notEqual(first, second);
  assert.ok(first.length <= 200);
  assert.ok(second.length <= 200);
  assert.ok(long.length <= 200);
});

test("does not collide when long idempotency inputs share the same prefix", () => {
  const scope = "scope-".repeat(100);
  const first = createRealtimeToolIdempotencyKey(scope, "delegate_task", "call-a");
  const second = createRealtimeToolIdempotencyKey(scope, "delegate_task", "call-b");

  assert.notEqual(first, second);
  assert.ok(first.length <= 200);
  assert.ok(second.length <= 200);
});

test("voice displays the email result and only plays the receipt and delivery notice, once each", async () => {
  const { VoiceAgentSession, createVoicePlaybackAgent, voiceInputConfig } = await import("./index.js");
  assert.equal(voiceInputConfig.turnDetection.createResponse, false);
  assert.deepEqual(createVoicePlaybackAgent("alloy").tools, []);
  const turnId = "00000000-0000-4000-8000-000000000014";
  const acknowledgement = "收到，我来处理。";
  const assistantText = "Gmail 有一封新邮件。";
  const spokenText = "任务已完成，结果已发到当前对话。";
  const screen: string[] = [];
  const sent: { response: { input: { content: { text: string }[] }[]; tool_choice: string; metadata: { jarvis_playback: string } } }[] = [];
  let submitted = 0;
  let finish!: () => void;
  const finished = new Promise<void>(resolve => { finish = resolve; });
  const voice = new VoiceAgentSession("session", {
    submit: async input => {
      assert.equal(input.text, "帮我看看新邮件");
      submitted++;
      return { turnId, acknowledgement, status: "accepted", assistantText: null };
    },
    get: async () => {
      await finished;
      return { turnId, acknowledgement, status: "completed", assistantText, spokenText };
    },
    changed: (_input, receipt) => { screen.push(receipt.assistantText ?? receipt.acknowledgement ?? ""); },
    error: assert.fail
  }, event => sent.push(event as unknown as (typeof sent)[number]), () => true, async () => undefined);
  voice.onTranscript("item", "帮我看看新邮件");
  voice.onTranscript("item", "帮我看看新邮件");
  await new Promise<void>(r => setImmediate(r));
  assert.deepEqual(screen, [acknowledgement]);
  voice.onPlaybackEvent({ type: "response.created", response: { id: "ack", metadata: sent[0]!.response.metadata } });
  finish();
  await new Promise<void>(r => setImmediate(r));
  assert.deepEqual(screen, [acknowledgement, assistantText]);
  assert.equal(submitted, 1);
  assert.equal(sent.length, 1);
  voice.onPlaybackEvent({ type: "output_audio_buffer.stopped", response_id: "other" });
  assert.equal(sent.length, 1);
  voice.onPlaybackEvent({ type: "output_audio_buffer.stopped", response_id: "ack" });
  assert.deepEqual(sent.map(e => e.response.input[0]!.content[0]!.text), [acknowledgement, spokenText]);
  assert.ok(!JSON.stringify(sent).includes(assistantText));
  assert.ok(sent.every(e => e.response.tool_choice === "none"));
});

test("disconnected voice never plays a late backend result", async () => {
  const { VoiceAgentSession } = await import("./index.js");
  const receipt = { turnId: "00000000-0000-4000-8000-000000000015", status: "accepted", acknowledgement: "收到", assistantText: null };
  let active = true;
  let finish!: () => void;
  const gate = new Promise<void>(r => { finish = r; });
  const spoken: unknown[] = [];
  const voice = new VoiceAgentSession("session", {
    submit: async () => receipt, get: async () => { await gate; return { ...receipt, status: "completed", assistantText: "结果" }; },
    changed: () => undefined, error: assert.fail
  }, event => spoken.push(event), () => active, async () => undefined);
  voice.onTranscript("input", "看下新邮件");
  await new Promise<void>(r => setImmediate(r));
  active = false;
  finish();
  await new Promise<void>(r => setImmediate(r));
  assert.equal(spoken.length, 1);
});

test("delegated progress stays on screen and a cancelled task only speaks its terminal notice", async () => {
  const { VoiceAgentSession } = await import("./index.js");
  const base = { turnId: "00000000-0000-4000-8000-000000000018", acknowledgement: "收到" };
  const notice = "任务已取消，详情已发到当前对话。";
  const progress = "已创建后台任务，任务号为 123。";
  const detail = "任务 123 已被用户取消。";
  const screen: (string | null)[] = [];
  const audio: { key: string; text: string }[] = [];
  const voice = new VoiceAgentSession("session", {
    submit: async () => ({ ...base, status: "delegated", assistantText: progress }),
    get: async () => ({ ...base, status: "failed", assistantText: detail, spokenText: notice }),
    changed: (_input, receipt) => screen.push(receipt.assistantText), error: assert.fail
  }, event => audio.push({ key: event.event_id, text: event.response.input[0].content[0].text }), () => true, async () => undefined);
  voice.onTranscript("item", "汇总文件");
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.deepEqual(screen, [progress, detail]);
  voice.onPlaybackEvent({ type: "response.created", response: { id: "ack", metadata: { jarvis_playback: audio[0]!.key } } });
  voice.onPlaybackEvent({ type: "output_audio_buffer.stopped", response_id: "ack" });
  assert.deepEqual(audio.map(item => item.text), ["收到", notice]);
});

test("a rejected receipt and a repeated transcript do not lose the delivery notice or interrupt new speech", async () => {
  const { VoiceAgentSession } = await import("./index.js");
  const final = "收到一封来自客户的新邮件。".repeat(95);
  const notice = "任务已完成，结果已发到当前对话。";
  const receipt = { turnId: "00000000-0000-4000-8000-000000000016", status: "completed",
    acknowledgement: null, assistantText: final, spokenText: notice };
  const spoken: { key: string; text: string }[] = [];
  const errors: string[] = [];
  const voice = new VoiceAgentSession("session", {
    submit: async () => receipt, get: assert.fail, changed: () => undefined, error: message => errors.push(message)
  }, event => spoken.push({ key: event.event_id, text: event.response.input[0].content[0].text }), () => true);
  voice.onTranscript("first", "查邮件");
  await new Promise<void>(resolve => setImmediate(resolve));
  voice.onPlaybackEvent({ type: "input_audio_buffer.speech_started", item_id: "second" });
  voice.onPlaybackEvent({ type: "error", error: { event_id: spoken[0]!.key } });
  voice.onTranscript("first", "查邮件");
  assert.equal(errors.length, 1);
  assert.equal(spoken.length, 1);
  voice.setPlaybackPaused(true);
  voice.onTranscript("second", "");
  assert.equal(spoken.length, 1);
  voice.setPlaybackPaused(false);
  for (let index = 1; index < spoken.length; index++) {
    const { key } = spoken[index]!;
    voice.onPlaybackEvent({ type: "response.created", response: { id: key, metadata: { jarvis_playback: key } } });
    voice.onPlaybackEvent({ type: "output_audio_buffer.stopped", response_id: key });
  }
  assert.deepEqual(spoken.map(part => part.text), [notice]);
});

test("interrupting a spoken conversational answer clears the rest of that answer", async () => {
  const { VoiceAgentSession } = await import("./index.js");
  const keys: string[] = [];
  const dialogue = "声音遇到墙壁会反射回来。".repeat(90);
  const voice = new VoiceAgentSession("session", {
    submit: async () => ({ turnId: "00000000-0000-4000-8000-000000000017", status: "completed",
      acknowledgement: null, assistantText: dialogue, spokenText: dialogue }),
    get: assert.fail, changed: () => undefined, error: assert.fail
  }, event => keys.push(event.event_id), () => true);
  voice.onTranscript("input", "你能解释一下回声吗？");
  await new Promise<void>(resolve => setImmediate(resolve));
  voice.onPlaybackEvent({ type: "response.created", response: { id: "result", metadata: { jarvis_playback: keys[0] } } });
  voice.onPlaybackEvent({ type: "output_audio_buffer.cleared" });
  assert.equal(keys.length, 1);
  assert.equal(voice.busy, false);
});

test("voiceInputConfig uses near-field noise reduction, Chinese transcription, and tuned server VAD", async () => {
  const { voiceInputConfig } = await import("./index.js");
  assert.deepEqual(voiceInputConfig, {
    noiseReduction: { type: "near_field" },
    transcription: { model: "gpt-4o-mini-transcribe", language: "zh" },
    turnDetection: {
      type: "server_vad",
      createResponse: false,
      interruptResponse: true,
      threshold: 0.6,
      prefixPaddingMs: 300,
      silenceDurationMs: 1000
    }
  });
});

test("VoiceAgentSession ignores non-actionable noise transcripts and accepts valid short replies", async () => {
  const { VoiceAgentSession } = await import("./index.js");
  const submitted: string[] = [];
  const sent: unknown[] = [];
  const voice = new VoiceAgentSession("session", {
    submit: async input => {
      submitted.push(input.text);
      return {
        turnId: `00000000-0000-4000-8000-0000000000${submitted.length.toString().padStart(2, "0")}`,
        status: "completed",
        acknowledgement: "收到",
        assistantText: "好的"
      };
    },
    get: assert.fail,
    changed: () => undefined,
    error: assert.fail
  }, event => sent.push(event), () => true);

  for (const [index, noise] of ["Eh.", "Uh...", ".", "呃"].entries()) {
    assert.equal(voice.onTranscript(`noise-${index}`, noise), false);
  }
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.deepEqual(submitted, []);
  assert.equal(sent.length, 0);

  for (const [index, valid] of ["好", "嗯", "ok", "帮我看看新邮件"].entries()) {
    assert.equal(voice.onTranscript(`valid-${index}`, valid), true);
  }
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.deepEqual(submitted, ["好", "嗯", "ok", "帮我看看新邮件"]);
  assert.equal(sent.length, 1);
});

test("VoiceAgentSession skips acknowledgement for pure conversation and speaks tool acknowledgement when it appears", async () => {
  const { VoiceAgentSession } = await import("./index.js");
  const spoken: string[] = [];
  const changedStates: Array<string | null | undefined> = [];
  let pollCount = 0;
  const voice = new VoiceAgentSession("session", {
    submit: async input => {
      if (input.itemId === "dialogue-1") {
        return {
          turnId: "00000000-0000-4000-8000-000000000021",
          status: "accepted",
          acknowledgement: null,
          assistantText: null
        };
      }
      if (input.itemId === "tool-1") {
        return {
          turnId: "00000000-0000-4000-8000-000000000022",
          status: "accepted",
          acknowledgement: null,
          assistantText: null
        };
      }
      return {
        turnId: "00000000-0000-4000-8000-000000000023",
        status: "completed",
        acknowledgement: "好的，我帮你查一下邮件。",
        assistantText: "共 0 封未读",
        spokenText: "任务已完成，结果已发到当前对话。"
      };
    },
    get: async turnId => {
      if (turnId === "00000000-0000-4000-8000-000000000021") {
        return {
          turnId,
          status: "completed",
          acknowledgement: null,
          assistantText: "我可以帮你查邮件、安排后台任务。",
          spokenText: "我可以帮你查邮件、安排后台任务。"
        };
      }
      pollCount++;
      if (pollCount === 1) {
        return {
          turnId,
          status: "accepted",
          acknowledgement: "好的，我帮你查一下邮件。",
          assistantText: null
        };
      }
      return {
        turnId,
        status: "completed",
        acknowledgement: "好的，我帮你查一下邮件。",
        assistantText: "共 1 封未读",
        spokenText: "任务已完成，结果已发到当前对话。"
      };
    },
    changed: (_input, receipt) => changedStates.push(receipt.acknowledgement),
    error: assert.fail
  }, event => {
    const sent = event as unknown as { response: { metadata: { jarvis_playback: string }; input: Array<{ content: Array<{ text: string }> }> } };
    spoken.push(sent.response.input[0]!.content[0]!.text);
    voice.onPlaybackEvent({ type: "response.created", response: { id: sent.response.metadata.jarvis_playback, metadata: sent.response.metadata } });
    voice.onPlaybackEvent({ type: "output_audio_buffer.stopped", response_id: sent.response.metadata.jarvis_playback });
  }, () => true, async () => undefined);

  voice.onTranscript("dialogue-1", "你能帮我做什么");
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.deepEqual(spoken, ["我可以帮你查邮件、安排后台任务。"]);

  spoken.length = 0;
  changedStates.length = 0;
  voice.onTranscript("tool-1", "查一下邮件");
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.deepEqual(changedStates, [null, "好的，我帮你查一下邮件。", "好的，我帮你查一下邮件。"]);
  assert.deepEqual(spoken, ["好的，我帮你查一下邮件。", "任务已完成，结果已发到当前对话。"]);

  spoken.length = 0;
  voice.onTranscript("already-done", "立刻完成的");
  await new Promise<void>(resolve => setImmediate(resolve));
  assert.deepEqual(spoken, ["任务已完成，结果已发到当前对话。"]);
});
