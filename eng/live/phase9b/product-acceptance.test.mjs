import test from "node:test";
import assert from "node:assert/strict";
import { mkdtemp, rm } from "node:fs/promises";
import { DatabaseSync } from "node:sqlite";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { runInNewContext } from "node:vm";
import {
  copySqliteRows,
  connectDesktopDebugger,
  createDesktopProcessCapture,
  normalizeFixedUiValue,
  normalizeSignalRBridgeValue,
  readDatabaseFacts,
  runTargetedGaps,
  runTargetedI,
  selectPrimerMessage,
  selectControlledAlpha,
  terminateOwnedDesktopNormally,
  validateContinuationAudit,
  validateCompleted,
  validatePending,
  validateRealtimeSessions,
  validQuestion
} from "./product-acceptance.mjs";

const conversationId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
const taskId = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
const executionId = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
const inputId = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";
const nonce = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee";
const primerMessageId = "55555555-5555-4555-8555-555555555555";
const assistantMessageId = "66666666-6666-4666-8666-666666666666";
const realtimeSessionId = "11111111-1111-4111-8111-111111111111";
const primerMessage = "A local device task will ask me to choose alpha or beta before it reads its assigned fixture. Keep this read-only context for my next request. For this message only, acknowledge it briefly in text.";
const threadId = "thread-private-01";
const oldTurnId = "turn-private-old";
const newTurnId = "turn-private-new";
const requestId = "request-private-01";
const allowedRoot = "/private/tmp/phase9b-fixture/allowed-root";
const fixturePath = allowedRoot + "/phase9b-nonce-fixture.json";
const fixtureSha = "a".repeat(64);

function liveEnv() {
  return {
    PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED: "1",
    PHASE9B_CODEX_PATH: "/private/tmp/codex",
    PHASE9B_PROVIDER_CONFIG_FILE: "/private/tmp/provider-source.json",
    PHASE9B_TARGETED_AUTH_METADATA: "/private/tmp/targeted-auth-metadata.json",
    PHASE9B_API_PATH: "/private/tmp/Jarvis.Api",
    PHASE9B_DEVICE_NODE_PATH: "/private/tmp/Jarvis.DeviceNode",
    PHASE9B_DESKTOP_APP_PATH: "/private/tmp/Jarvis.app",
    PHASE9B_SECURITY_REMEDIATION_STATUS: "RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE"
  };
}

test("failed preparation preserves its error after an already-cleaned runtime", async () => {
  const result = await runTargetedGaps({
    argv: ["--run-targeted-gaps"], env: liveEnv(),
    dependencies: {
      allocateLoopbackPort: async () => ({ host: "127.0.0.1", port: 45678 }),
      createSession: () => ({
        prepare: async () => { throw Object.assign(new Error(), { code: "BLOCKED_CODEX_AUTH" }); },
        finish: async () => false
      })
    }
  });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "BLOCKED_CODEX_AUTH");
  assert.equal(result.failureStage, "prepare");
  assert.equal(result.cleaned, true);
});

function questionJson(isOther = true, secondLabel = "beta", isSecret = false) {
  return JSON.stringify([{
    header: "Choice",
    id: "choice",
    question: "Choose alpha or beta",
    isOther,
    isSecret,
    options: [
      { description: "controlled option", label: "alpha" },
      { description: "controlled option", label: secondLabel }
    ]
  }]);
}

function makeFacts({ complete = false, duplicate = false } = {}) {
  if (!current.sent && !current.prematureTask) return { tasks: [], executions: [], inputs: [], events: [], approvals: [] };
  const task = {
    Id: taskId,
    ConversationId: conversationId,
    CreatedByMessageId: current.wrongSourceMessage ? "99999999-9999-4999-8999-999999999999" : primerMessageId,
    WorkerKind: 2,
    Status: complete ? 7 : 4,
    RealtimeSourceCount: 1,
    CapabilityEnvelopeJson: JSON.stringify({
      readFiles: true, writeFiles: false, runCommands: false, network: false, allowedRoots: [allowedRoot]
    }),
    ResultSummary: complete ? "fixture " + nonce + " selected alpha" : null
  };
  const execution = {
    Id: executionId,
    TaskId: taskId,
    WorkerKind: 2,
    Status: complete ? 4 : 7,
    CodexThreadId: threadId,
    CodexTurnId: complete ? newTurnId : oldTurnId
  };
  const input = {
    Id: inputId,
    TaskId: taskId,
    ExecutionId: executionId,
    RequestId: requestId,
    ThreadId: threadId,
    TurnId: oldTurnId,
    QuestionsJson: questionJson(),
    AnswersJson: complete ? JSON.stringify({ choice: { answers: ["alpha"] } }) : null,
    Status: complete ? 1 : 0
  };
  const events = [
    { EventType: "codex.turn.starting", ClientEventId: "initial-start", PayloadJson: "{}" },
    { EventType: "codex.turn.started", ClientEventId: "initial-started", PayloadJson: "{}" }
  ];
  if (complete) {
    const audit = {
      continuationInputId: inputId,
      threadId,
      previousTurnId: oldTurnId
    };
    events.push({
      EventType: "codex.turn.starting",
      ClientEventId: "codex-continuation-starting:" + inputId.replaceAll("-", ""),
      PayloadJson: JSON.stringify({ ...audit, newTurnId: null })
    });
    events.push({
      EventType: "codex.turn.started",
      ClientEventId: "continuation-started",
      PayloadJson: JSON.stringify({ ...audit, newTurnId })
    });
    events.push({
      EventType: "codex.progress", ClientEventId: "codex-attachment-read:" + newTurnId + ":0",
      PayloadJson: JSON.stringify({ kind: "attachmentRead", attachmentIndex: 0 })
    });
    events.push({ EventType: "task.completed" });
    if (duplicate) events.push({ EventType: "task.completed" });
  }
  return { tasks: [task], executions: [execution], inputs: [input], events, approvals: [] };
}

let current;

function fakeDependencies(env, { duplicate = false, prepareError = null, delayDeviceReady = false, delayRestoredFeed = false, gapsMode = false, terminalFailure = false, initialConversationCount, initialMessageCount = 0, preexistingTask = false, preexistingUiTask = false, prematureTask = false, wrongSourceMessage = false, taskCompletionErrorCode, stalledRealtime = false, realtimeSequence, taskInputCase = null, fixtureCase = null } = {}) {
  current = {
    sent: false, primerSent: false, prematureTask: false, wrongSourceMessage, taskCompletionErrorCode, answered: false, restartCount: 0, finishCount: 0, closeCount: 0, deviceReadyReads: 0,
    paused: false, sessions: [], messageCount: 0, maxSequence: 0, desktopChildren: [], desktopQuitCount: 0,
    desktopRestartCount: 0, continuationDraft: false, realtimeReadCount: 0, connectUiClickCount: 0
  };
  const optionsSeen = [];
  const sessionOptionsValue = {
    directories: {
      allowedRoot,
      database: "/private/tmp/phase9b-fixture/database",
      desktopProfile: "/private/tmp/phase9b-fixture/desktop-profile"
    },
    safetyIdentifierSalt: "s".repeat(48)
  };
  const session = {
    isolation: sessionOptionsValue,
    privatePaths: { nonceFixturePath: fixturePath },
    async prepare() {
      if (prepareError) throw prepareError;
      return { status: "PREPARED" };
    },
    async start() {
      assert.deepEqual(this.options.desktopArguments.slice(0, 2), [
        "--phase9b-live", "--force-renderer-accessibility"
      ]);
      assert.ok(this.options.desktopArguments.some((item) => item.startsWith("--remote-debugging-port=")));
      assert.equal(this.options.desktopArguments.includes("--phase9b-observe-realtime"), gapsMode);
      optionsSeen.push(this.options.targetedAuthMetadataPath);
      if (gapsMode) this.options.processSupervisor.spawnProcess(this.options.desktopExecutablePath, [], {});
      return { status: "STARTED" };
    },
    async observe() {
      const usedTasks = current.sent || current.prematureTask ? 1 : 0;
      let deviceOnline = 1;
      if (delayDeviceReady && current.restartCount === 1 && current.deviceReadyReads === 0) {
        current.deviceReadyReads += 1;
        deviceOnline = 0;
      }
      return {
        status: "OBSERVED",
        services: { api: "started", desktop: "started", deviceNode: "started" },
        device: { registered: true, online: deviceOnline },
        conversation: { messageCount: current.messageCount },
        facts: { codexTasks: usedTasks },
        budgets: {
          limits: {
            codexTasks: 1, retries: 1,
            ...(gapsMode ? { providerRequests: 12, realtimeConnections: 4 } : {})
          },
          used: {
            codexTasks: usedTasks, retries: 0,
            ...(gapsMode ? { providerRequests: 2, realtimeConnections: current.sessions.length } : {})
          }
        }
      };
    },
    async restart(service) {
      assert.ok(["deviceNode", "api", "desktop"].includes(service));
      if (service === "deviceNode") current.restartCount += 1;
      if (service === "desktop") {
        current.desktopRestartCount += 1;
        this.options.processSupervisor.spawnProcess(this.options.desktopExecutablePath, [], {});
      }
      return { status: "RESTARTED", service };
    },
    async finish() {
      current.finishCount += 1;
      return { status: "FINISHED", removed: true };
    },
    get options() { return this._options; },
    set options(value) { this._options = value; }
  };
  const createSession = (options) => {
    session.options = options;
    return session;
  };
  const page = {
    async readTestId(id) {
      if (delayRestoredFeed && current.desktopRestartCount > 0 && !current.restoreFeedReady) {
        if (id === "phase9b-conversation-id" || id === "phase9b-terminal-task-id") return "";
        if (id === "phase9b-terminal-task-count") {
          current.restoreFeedReady = true;
          return 0;
        }
      }
      if (id === "phase9b-realtime-status") {
        const index = current.realtimeReadCount++;
        const value = Array.isArray(realtimeSequence)
          ? realtimeSequence[Math.min(index, realtimeSequence.length - 1)]
          : stalledRealtime ? "disconnected" : "connected";
        return normalizeFixedUiValue(id, value);
      }
      const map = {
        "phase9b-app-status": "ready",
        "phase9b-conversation-id": conversationId,
        "phase9b-message-count": String(current.messageCount || (current.sent ? 1 : 0)),
        "phase9b-task-count": (current.sent && !current.answered) || current.prematureTask || preexistingUiTask ? "1" : "0",
        "phase9b-device-status": "ready",
        "phase9b-codex-task-status": current.answered ? "ready" : "running",
        "phase9b-user-input-status": current.answered ? "ready" : current.sent
          ? ["ui-ready", "malformed", "message-enums", "message-empty", "message-malicious", "ipc-values", "ipc-malicious", "event-overflow"].includes(taskInputCase)
            ? "ready" : "pending"
          : "ready",
        "phase9b-delegate-tool-advertised": taskInputCase === "ipc-values" ? "1" : undefined,
        "phase9b-delegate-text-response-count": taskInputCase === "ipc-values" ? "2" : undefined,
        "phase9b-delegate-tool-response-count": taskInputCase === "ipc-values" ? "0" : undefined,
        "phase9b-delegate-sdk-call-count": taskInputCase === "ipc-values" ? "0" : undefined,
        "phase9b-delegate-ipc-start-count": taskInputCase === "ipc-values" ? "2"
          : taskInputCase === "ipc-malicious" ? "private-ipc-start-marker" : undefined,
        "phase9b-delegate-ipc-success-count": taskInputCase === "ipc-values" ? "0"
          : taskInputCase === "ipc-malicious" ? "private-ipc-success-marker" : undefined,
        "phase9b-delegate-ipc-error-count": taskInputCase === "ipc-values" ? "128"
          : taskInputCase === "ipc-malicious" ? "private-ipc-error-marker" : undefined,
        "phase9b-delegate-ipc-last-error-category": taskInputCase === "ipc-values" ? "forbidden"
          : taskInputCase === "ipc-malicious" ? "private-ipc-category-marker" : undefined,
        "phase9b-signalr-status": current.paused ? "disconnected" : "connected",
        "phase9b-terminal-task-count": current.answered ? "1" : "0",
        "phase9b-terminal-task-id": current.answered ? taskId : "",
        "phase9b-terminal-task-status": current.answered ? "succeeded" : "",
        "phase9b-artifact-count": "0",
        "phase9b-artifact-restore-status": current.answered ? "complete" : "unavailable",
        "phase9b-notification-count": current.sent ? "1" : "0",
        "phase9b-completed-notification-count": current.answered && !current.paused ? "1" : "0"
      };
      return normalizeFixedUiValue(id, map[id]);
    },
    async clickTestId(id) {
      if (id === "phase9b-send-fixture") {
        if (current.continuationDraft) {
          assert.equal(current.continuitySent, undefined);
          current.continuitySent = true;
          current.continuationDraft = false;
          current.messageCount += 1;
          current.maxSequence += 1;
        } else if (!current.primerSent) {
          current.primerSent = true;
          current.prematureTask = prematureTask;
          current.messageCount = 2;
          current.maxSequence = 2;
        } else {
          assert.equal(current.sent, false);
          current.sent = true;
          current.prematureTask = false;
          current.messageCount = 3;
          current.maxSequence = 3;
        }
      } else if (id === "phase9b-answer-input") {
        assert.equal(current.answered, false);
        current.answered = true;
      } else {
        assert.equal(id, "phase9b-connect-realtime");
        current.connectUiClickCount += 1;
      }
    },
    async fillFixtureInput(value) {
      if (value === primerMessage) {
        assert.equal(current.primerSent, false);
        return true;
      }
      if (value === "Phase 9B restored conversation continuity check. Reply briefly without delegating any task.") {
        current.continuationDraft = true;
        return true;
      }
      assert.match(value, /call delegate_task exactly once/);
      assert.match(value, /native request_user_input tool/);
      assert.match(value, /exactly one question with id choice, isSecret false/);
      assert.match(value, /exactly the options alpha followed by beta/);
      assert.match(value, /without a Recommended suffix/);
      assert.match(value, /Omit autoResolutionMs/);
      assert.match(value, /Wait for my explicit answer/);
      assert.match(value, /Queue the task now/);
      assert.match(value, /read only the fixture file/);
      assert.match(value, /The device worker will ask for my answer after the task starts/);
      assert.ok(value.includes(fixturePath));
      assert.doesNotMatch(value, /[\r\n]/);
      assert.doesNotMatch(value, /tool_choice/);
      const argumentsMarker = "delegate_task arguments: ";
      const argumentsStart = value.indexOf(argumentsMarker) + argumentsMarker.length;
      assert.ok(argumentsStart >= argumentsMarker.length);
      assert.doesNotMatch(value.slice(0, argumentsStart), /wait for my answer/i);
      assert.deepEqual(JSON.parse(value.slice(argumentsStart)), {
        goal: "Before any other action, use the native request_user_input tool to ask exactly one question with id choice, "
          + "isSecret false, and exactly the options alpha followed by beta. Use those exact labels without a Recommended suffix. "
          + "Omit autoResolutionMs because an explicit answer is required. Wait for my explicit answer. After the answer, read only the fixture file at "
          + JSON.stringify(fixturePath) + " using read_task_attachment with attachmentIndex 0 and return the fixture nonce and selected answer only. Do not read any other file, write files, run commands, "
          + "access the network, request approval, or take any other action.",
        expectedOutput: null,
        requiredCapabilities: ["localFiles"],
        preferredDeviceId: null,
        sourceMessageIds: [primerMessageId],
        attachmentRefs: ["file://" + fixturePath + "#sha256=" + fixtureSha],
        capabilityEnvelope: {
          readFiles: true,
          writeFiles: false,
          runCommands: false,
          network: false,
          allowedRoots: [allowedRoot]
        }
      });
      current.prompt = value;
      return true;
    },
    async selectAlpha() {
      current.selectCount = (current.selectCount ?? 0) + 1;
      return true;
    },
    async pauseSignalR() { current.paused = true; return "paused"; },
    async resumeSignalR() { current.paused = false; return "connected"; },
    async getSignalRState() { return current.paused ? "paused" : "connected"; },
    async close() { current.closeCount += 1; }
  };
  const spawnProcess = (command, args, spawnOptions) => {
      if (!gapsMode) return { command, args, spawnOptions };
    const child = { pid: 80_000 + current.desktopChildren.length, exitCode: null, signalCode: null };
    current.desktopChildren.push({ command, child });
    return child;
  };
  return {
    current,
    optionsSeen,
    session,
    page,
    createSession,
    allocateLoopbackPort: async () => ({ host: "127.0.0.1", port: 45678 }),
    connectDesktop: async (port, _dependencies, signal, expectedUrl) => {
      assert.equal(port, 45678);
      current.connectCount = (current.connectCount ?? 0) + 1;
      current.connectCalls ??= [];
      current.connectCalls.push({ signal, expectedUrl });
      return page;
    },
    spawnProcess,
    terminateDesktop: async (owned, expectedExecutable) => {
      assert.equal(owned.executable, expectedExecutable);
      const entry = current.desktopChildren.find((item) => item.child.pid === owned.pid);
      assert.ok(entry && entry.child.exitCode === null);
      entry.child.exitCode = 0;
      current.desktopQuitCount += 1;
      for (const row of current.sessions) {
        if (row.Status === 1 && row.EndedAtMs === null) { row.Status = 3; row.EndedAtMs = row.StartedAtMs + 1; }
      }
      return true;
    },
    readFixtureHash: async (path, root) => {
      assert.equal(path, fixturePath);
      assert.equal(root, allowedRoot);
      return fixtureSha;
    },
    readFixture: async (path, root) => {
      assert.equal(path, fixturePath);
      assert.equal(root, allowedRoot);
      if (fixtureCase === "read-invalid") {
        throw Object.assign(new Error("private-fixture-read-marker"), { code: "FIXTURE_INVALID" });
      }
      if (fixtureCase === "read-interrupted") {
        throw Object.assign(new Error("private-fixture-read-marker"), { code: "INTERRUPTED" });
      }
      return { nonce, sha256: fixtureSha };
    },
    readFacts: async ({ databasePath, conversationId: observedConversation, allowedRoot: root }) => {
      assert.equal(databasePath, "/private/tmp/phase9b-fixture/database/jarvis.db");
      assert.equal(root, allowedRoot);
      assert.ok(observedConversation === null || observedConversation === conversationId);
      const facts = makeFacts({ complete: current.answered, duplicate });
      if (current.answered && fixtureCase === "attachment-read-unconfirmed") {
        facts.events = facts.events.filter((event) => event.EventType !== "codex.progress");
      }
      if (current.answered && fixtureCase === "result-invalid") facts.tasks[0].ResultSummary = null;
      if (current.answered && fixtureCase === "result-missing-nonce") facts.tasks[0].ResultSummary = "selected alpha";
      if (current.answered && fixtureCase === "result-missing-alpha") {
        facts.tasks[0].ResultSummary = "fixture " + nonce + " selected beta";
      }
      if (terminalFailure && current.sent && !current.answered) facts.tasks[0].Status = 8;
      if (observedConversation === null) {
        current.noTaskFactsReads = (current.noTaskFactsReads ?? 0) + 1;
        return {
          ...facts,
          ...(preexistingTask ? { tasks: [{ Id: taskId }] } : {}),
          conversationCount: initialConversationCount === undefined
            ? (gapsMode ? 1 : 0) : initialConversationCount,
          sessions: [], notifications: [], messageProgress: { count: initialMessageCount, maxSequence: 0 }
        };
      }
      if (current.sessions.length === 0) {
        current.sessions.push({ Id: "11111111-1111-4111-8111-111111111111", ConversationId: conversationId, Status: 1, StartedAtMs: 0, EndedAtMs: null });
      }
      if (current.answered && current.sessions.length === 1) {
        current.sessions[0].Status = 2;
        current.sessions[0].EndedAtMs = 40_000;
        current.sessions.push({ Id: "22222222-2222-4222-8222-222222222222", ConversationId: conversationId, Status: 1, StartedAtMs: 40_000, EndedAtMs: null });
      }
      if (current.answered && current.taskCompletionErrorCode !== undefined) {
        facts.tasks[0].Status = 8;
        facts.tasks[0].ErrorCode = current.taskCompletionErrorCode;
        facts.executions[0].Status = 5;
        facts.inputs[0].Status = 1;
        facts.events = facts.events.filter((event) => event.EventType !== "task.completed");
        facts.events.push({ EventType: "task.failed", ClientEventId: "task-failed", PayloadJson: "private-task-failed-payload-marker" });
      }
      if (current.desktopRestartCount > 0 && current.sessions.length === 2) {
        current.sessions.push({ Id: "33333333-3333-4333-8333-333333333333", ConversationId: conversationId, Status: 1, StartedAtMs: 40_001, EndedAtMs: null });
      }
      const notifications = current.answered
        ? [
            { Id: "44444444-4444-4444-8444-444444444444", TaskId: taskId, Type: "task.completed", Status: 1 },
            { Id: "55555555-5555-4555-8555-555555555555", TaskId: taskId, Type: "task.needsUserInput", Status: 3 }
          ]
        : [];
      if (current.sent && !current.answered) {
        if (taskInputCase === "db-absent") {
          facts.tasks = [];
          facts.executions = [];
          facts.inputs = [];
          facts.events = [];
          facts.approvals = [];
        } else if (taskInputCase === "terminal" && facts.tasks.length === 1) {
          facts.tasks[0].Status = 8;
        } else if (taskInputCase === "non-codex" && facts.tasks.length === 1) {
          facts.tasks[0].WorkerKind = 1;
        } else if (taskInputCase === "pending-state-invalid" && facts.tasks.length === 1) {
          facts.executions[0].Status = 6;
        } else if (taskInputCase === "pending-envelope-invalid" && facts.tasks.length === 1) {
          facts.tasks[0].CapabilityEnvelopeJson = "private-envelope-marker";
        } else if (taskInputCase === "pending-question-invalid" && facts.tasks.length === 1) {
          facts.inputs[0].QuestionsJson = "private-question-marker";
        } else if (taskInputCase === "malformed" && facts.tasks.length === 1) {
          facts.tasks[0].WorkerKind = "private-worker-kind-marker";
          facts.tasks[0].Status = "private-task-state-marker";
          facts.tasks[0].ResultSummary = "private-result-marker";
          facts.executions[0].Status = "private-execution-state-marker";
          facts.inputs[0].Status = "private-input-state-marker";
          facts.inputs[0].QuestionsJson = "private-question-marker";
          facts.events[0].PayloadJson = "private-event-marker";
          facts.approvals = [{ RequestedActionJson: "private-approval-marker" }];
        }
        if (taskInputCase === "event-overflow") {
          facts.events = Array.from({ length: 140 }, () => ({ EventType: "private-event-marker" }));
        }
        if (taskInputCase === "recovered-origin-invalid" && current.restartCount > 0 && facts.tasks.length === 1) {
          facts.tasks[0].WorkerKind = 1;
        }
      } else if (current.primerSent && taskInputCase === "primer-facts-invalid") {
        facts.tasks = null;
      }
      const normalizedMessages = current.sent && taskInputCase === "message-enums"
        ? [
          { Role: 0, InputModality: 0, OutputModality: 0, Status: 0 },
          { Role: 1, InputModality: null, OutputModality: 1, Status: 2 }
        ]
        : current.sent && taskInputCase === "message-empty" ? []
          : current.sent && taskInputCase === "message-malicious" ? [{
            Role: "private-message-role-marker",
            InputModality: "private-input-modality-marker",
            OutputModality: "private-output-modality-marker",
            Status: "private-message-status-marker"
          }] : current.primerSent ? [
            { Id: taskInputCase === "primer-id-invalid" ? "private-primer-message-id-marker" : primerMessageId,
              Role: 0, InputModality: 1, OutputModality: null, Status: 2,
              RealtimeSessionId: realtimeSessionId, Sequence: 1, IsTypedSubmission: 1 },
            { Id: assistantMessageId, Role: 1, InputModality: null, OutputModality: 1, Status: 2,
              RealtimeSessionId: realtimeSessionId, Sequence: 2, IsTypedSubmission: 0 },
            ...(current.sent ? [{ Id: "77777777-7777-4777-8777-777777777777", Role: 0,
              InputModality: 1, OutputModality: null, Status: 2, RealtimeSessionId: realtimeSessionId,
              Sequence: 3, IsTypedSubmission: 1 }] : [])
          ] : [];
      return {
        ...facts,
        ...(normalizedMessages === undefined ? {} : { normalizedMessages }),
        conversationCount: 1,
        sessions: current.sessions.map((row) => ({ ...row })),
        notifications,
        messageProgress: { count: current.messageCount, maxSequence: current.maxSequence }
      };
    },
    sleep: async () => {
      current.sleepCount = (current.sleepCount ?? 0) + 1;
      if (gapsMode && current.sleepCount > 2) throw Object.assign(new Error("fixture timeout"), { code: "TIMEOUT" });
    }
  };
}

test("offline gate rejects default invocation before creating a session or allocating a port", async () => {
  let calls = 0;
  const result = await runTargetedI({
    argv: [],
    env: liveEnv(),
    dependencies: {
      createSession() { calls += 1; },
      allocateLoopbackPort() { calls += 1; }
    }
  });
  assert.equal(result.status, "BLOCKED");
  assert.equal(result.errorCategory, "OFFLINE_GATES_REQUIRED");
  assert.equal(calls, 0);
  assert.equal(result.evidenceStatus, "LIVE_PARTIAL");
  assert.equal(Object.hasOwn(result, "taskCompletionObservation"), false);
  assert.equal(result.normalQuitCompleted, false);
});

test("gaps mode requires its exact explicit flag and all offline gates before session creation", async () => {
  let calls = 0;
  const dependencies = {
    createSession() { calls += 1; },
    allocateLoopbackPort() { calls += 1; }
  };
  const denied = await runTargetedGaps({ argv: ["--run-targeted-i"], env: liveEnv(), dependencies });
  assert.equal(denied.scenario, "product-acceptance-gaps");
  assert.equal(denied.status, "BLOCKED");
  assert.equal(denied.errorCategory, "OFFLINE_GATES_REQUIRED");
  assert.equal(calls, 0);
  const allowedGate = await runTargetedGaps({
    argv: ["--run-targeted-gaps"], env: { ...liveEnv(), PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED: "0" }, dependencies
  });
  assert.equal(allowedGate.errorCategory, "OFFLINE_GATES_REQUIRED");
  assert.equal(calls, 0);
});

test("the default process.env object passes the opt-in gate without copying ambient variables", async () => {
  const names = [
    "PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED",
    "PHASE9B_CODEX_PATH",
    "PHASE9B_PROVIDER_CONFIG_FILE",
    "PHASE9B_TARGETED_AUTH_METADATA",
    "PHASE9B_API_PATH",
    "PHASE9B_DEVICE_NODE_PATH",
    "PHASE9B_DESKTOP_APP_PATH",
    "PHASE9B_SECURITY_REMEDIATION_STATUS",
    "PHASE9B_FINAL_AUTH_METADATA",
    "PHASE9B_FINAL_CANDIDATE_SHA",
    "PHASE9B_CODEX_HOME",
    "PHASE9B_ISOLATED_CODEX_HOME"
  ];
  const saved = new Map(names.map((name) => [name, process.env[name]]));
  let calls = 0;
  try {
    for (const name of names) delete process.env[name];
    process.env.PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED = "1";
    const result = await runTargetedI({
      argv: ["--run-targeted-i"],
      dependencies: {
        createSession() { calls += 1; },
        allocateLoopbackPort() { calls += 1; }
      }
    });
    assert.equal(result.errorCategory, "INVALID_LIVE_CONFIGURATION");
    assert.equal(calls, 0);
  } finally {
    for (const name of names) {
      if (saved.get(name) === undefined) delete process.env[name];
      else process.env[name] = saved.get(name);
    }
  }
});

test("offline gate and configuration are checked before provider/session boundaries", async () => {
  let calls = 0;
  const env = liveEnv();
  env.PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED = "0";
  const denied = await runTargetedI({
    argv: ["--run-targeted-i"], env,
    dependencies: { createSession() { calls += 1; } }
  });
  assert.equal(denied.errorCategory, "OFFLINE_GATES_REQUIRED");
  assert.equal(calls, 0);

  const invalid = await runTargetedI({
    argv: ["--run-targeted-i"],
    env: { ...liveEnv(), PHASE9B_TARGETED_AUTH_METADATA: undefined },
    dependencies: { createSession() { calls += 1; } }
  });
  assert.equal(invalid.status, "BLOCKED");
  assert.equal(invalid.errorCategory, "INVALID_LIVE_CONFIGURATION");
  assert.equal(calls, 0);
});

test("targeted I drives one real UI task, one owned restart, one alpha answer, and safe partial output", async () => {
  const env = liveEnv();
  const dependencies = fakeDependencies(env, { delayDeviceReady: true });
  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env,
    dependencies
  });

  assert.equal(result.status, "PASS", JSON.stringify(result));
  assert.equal(Object.hasOwn(result, "failureStage"), false);
  assert.equal(Object.hasOwn(result, "realtimeState"), false);
  assert.equal(Object.hasOwn(result, "taskInputObservation"), false);
  assert.equal(Object.hasOwn(result, "taskInputFailureCheck"), false);
  assert.equal(Object.hasOwn(result, "fixtureFailureCheck"), false);
  assert.equal(result.evidenceStatus, "LIVE_PARTIAL");
  assert.equal(result.deviceNodeRestarts, 1);
  assert.equal(result.cleaned, true);
  assert.equal(result.normalQuitCompleted, false);
  assert.equal(result.automation.booleans.sameTask, true);
  assert.equal(result.automation.booleans.sameExecution, true);
  assert.equal(result.automation.booleans.sameThread, true);
  assert.equal(result.automation.booleans.continuationUsed, true);
  assert.equal(result.automation.booleans.answerConsumed, true);
  assert.equal(result.automation.booleans.fixtureUnchanged, true);
  assert.equal(result.automation.counts.codexTasks, 1);
  assert.equal(result.automation.ids.codexThreadIdHash.length, 64);
  assert.equal(result.automation.ids.codexTurnIdHash.length, 64);
  assert.equal(result.automation.ids.requestIdHash.length, 64);
  assert.equal(dependencies.current.restartCount, 1);
  assert.equal(dependencies.current.deviceReadyReads, 1);
  assert.equal(dependencies.current.finishCount, 1);
  assert.equal(dependencies.current.closeCount, 1);
  assert.equal(dependencies.current.selectCount, 1);
  assert.equal(dependencies.current.primerSent, true);
  assert.equal(dependencies.optionsSeen[0], env.PHASE9B_TARGETED_AUTH_METADATA);

  const serialized = JSON.stringify(result);
  for (const secret of [fixturePath, nonce, threadId, oldTurnId, newTurnId, requestId, dependencies.current.prompt]) {
    assert.equal(serialized.includes(secret), false);
  }
});

test("task-completion fixture failures expose only fixed checks and preserve other error categories", async () => {
  const env = liveEnv();
  for (const [fixtureCase, check] of [
    ["read-invalid", "fixture-read-invalid"],
    ["result-invalid", "result-invalid"],
    ["result-missing-nonce", "result-missing-nonce"],
    ["result-missing-alpha", "result-missing-alpha"],
    ["attachment-read-unconfirmed", "attachment-read-unconfirmed"]
  ]) {
    const dependencies = fakeDependencies(env, { fixtureCase });
    const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
    assert.equal(result.status, "FAIL", check);
    assert.equal(result.errorCategory, "FIXTURE_INVALID", check);
    assert.equal(result.failureStage, "task-completion", check);
    assert.equal(result.fixtureFailureCheck, check);
    assert.equal(dependencies.current.restartCount, 1);
    const output = JSON.stringify(result);
    for (const secret of [fixturePath, nonce, fixtureSha, dependencies.current.prompt, "private-fixture-read-marker"]) {
      assert.equal(output.includes(secret), false, check);
    }
  }

  const otherReadError = fakeDependencies(env, { fixtureCase: "read-interrupted" });
  const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies: otherReadError });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "INTERRUPTED");
  assert.equal(result.failureStage, "task-completion");
  assert.equal(Object.hasOwn(result, "fixtureFailureCheck"), false);
});

test("targeted gaps mode proves bounded restart, SignalR catch-up, normal quit, and same-profile restore with fake boundaries", async () => {
  const env = liveEnv();
  const dependencies = fakeDependencies(env, { gapsMode: true, delayRestoredFeed: true });
  const controller = new AbortController();
  const result = await runTargetedGaps({
    argv: ["--run-targeted-gaps"], env, signal: controller.signal, dependencies
  });
  assert.equal(result.status, "PASS", JSON.stringify(result));
  assert.equal(Object.hasOwn(result, "failureStage"), false);
  assert.equal(Object.hasOwn(result, "realtimeState"), false);
  assert.equal(Object.hasOwn(result, "taskInputObservation"), false);
  assert.equal(result.evidenceStatus, "LIVE_PARTIAL");
  assert.equal(result.scenario, "product-acceptance-gaps");
  assert.equal(result.deviceNodeRestarts, 1);
  assert.equal(result.cleaned, true);
  assert.equal(result.normalQuitCompleted, true);
  for (const key of [
    "signalrPaused", "oldSessionRotated", "newSessionConnected", "shutdownAcknowledged",
    "normalQuitCompleted", "automaticRefresh", "conversationRestored", "noExtraConversation",
    "noOrphanConnectedSession", "messageSequenceContinues"
  ]) assert.equal(result.automation.booleans[key], true, key);
  assert.equal(result.automation.counts.codexTasks, 1);
  assert.equal(result.automation.counts.conversationCount, 1);
  assert.equal(result.automation.counts.notificationCount, 1);
  assert.equal(result.automation.counts.realtimeConnectionCount, 3);
  assert.equal(dependencies.current.restartCount, 1);
  assert.equal(dependencies.current.desktopRestartCount, 1);
  assert.equal(dependencies.current.desktopQuitCount, 2);
  assert.equal(dependencies.current.restoreFeedReady, true);
  assert.equal(dependencies.current.continuitySent, true);
  assert.equal(dependencies.current.connectCount, 2);
  assert.equal(dependencies.current.connectCalls.length, 2);
  for (const call of dependencies.current.connectCalls) {
    assert.strictEqual(call.signal, controller.signal);
    assert.equal(call.expectedUrl,
      "file:///private/tmp/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html");
  }
  assert.equal(dependencies.current.finishCount, 1);
  assert.equal(dependencies.optionsSeen.length, 1);
  const serialized = JSON.stringify(result);
  for (const secret of [fixturePath, nonce, threadId, oldTurnId, newTurnId, requestId, dependencies.current.prompt]) {
    assert.equal(serialized.includes(secret), false);
  }
});

test("gaps mode accepts zero or one startup conversation and rejects invalid counts or existing tasks", async () => {
  const env = liveEnv();
  const emptyProfile = fakeDependencies(env, { gapsMode: true, initialConversationCount: 0 });
  const emptyResult = await runTargetedGaps({
    argv: ["--run-targeted-gaps"], env, dependencies: emptyProfile
  });
  assert.equal(emptyResult.status, "PASS", JSON.stringify(emptyResult));
  assert.equal(emptyResult.cleaned, true);

  for (const options of [
    { initialConversationCount: 2 },
    { initialConversationCount: -1 },
    { initialConversationCount: 1.5 },
    { initialConversationCount: "1" },
    { initialConversationCount: Number.NaN },
    { initialConversationCount: 1, initialMessageCount: 1 },
    { initialConversationCount: 1, preexistingTask: true }
  ]) {
    const dependencies = fakeDependencies(env, { gapsMode: true, ...options });
    const result = await runTargetedGaps({
      argv: ["--run-targeted-gaps"], env, dependencies
    });
    assert.equal(result.status, "FAIL", JSON.stringify(result));
    assert.equal(result.errorCategory, "PREEXISTING_TASK");
    assert.equal(result.cleaned, true);
    assert.equal(dependencies.current.sent, false);
  }
});

test("primer source selection accepts one persisted typed UI message and rejects ambiguous origins", () => {
  const echo = {
    Id: "88888888-8888-4888-8888-888888888888", Role: 0, InputModality: 1, Status: 2,
    RealtimeSessionId: realtimeSessionId, Sequence: 7, IsTypedSubmission: 0
  };
  const primer = {
    Id: primerMessageId, Role: 0, InputModality: 1, Status: 2,
    RealtimeSessionId: realtimeSessionId, Sequence: 8, IsTypedSubmission: 1
  };
  assert.equal(selectPrimerMessage([echo, primer], 6, realtimeSessionId), primer);
  assert.throws(() => selectPrimerMessage([
    primer, { ...primer, Id: "99999999-9999-4999-8999-999999999999", Sequence: 9 }
  ], 6, realtimeSessionId), { code: "UNEXPECTED_DUPLICATE" });
  assert.throws(() => selectPrimerMessage([
    { ...primer, RealtimeSessionId: "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa" }
  ], 6, realtimeSessionId), { code: "REALTIME_UNAVAILABLE" });
  assert.equal(selectPrimerMessage([
    { ...primer, Role: 1 }, { ...primer, Sequence: 9, Status: 1 }
  ], 6, realtimeSessionId), null);
});

test("targeted I fails closed if the context-only primer creates a task", async () => {
  const env = liveEnv();
  const dependencies = fakeDependencies(env, { prematureTask: true });
  const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "TASK_ORIGIN_INVALID");
  assert.equal(result.failureStage, "task-input");
  assert.equal(result.taskInputFailureCheck, "primer-task-present");
  assert.equal(dependencies.current.primerSent, true);
  assert.equal(dependencies.current.sent, false);
  assert.equal(dependencies.current.finishCount, 1);
});

test("targeted I rejects a pending task created from a different source message", async () => {
  const env = liveEnv();
  const dependencies = fakeDependencies(env, { wrongSourceMessage: true });
  const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "TASK_ORIGIN_INVALID");
  assert.equal(result.failureStage, "task-input");
  assert.equal(result.taskInputFailureCheck, "primer-source-mismatch");
  assert.equal(result.cleaned, true);
  assert.equal(dependencies.current.restartCount, 0);
  assert.equal(dependencies.current.finishCount, 1);
});

test("task-input origin checks use the fixed enum and are omitted after task-input", async () => {
  const env = liveEnv();
  for (const [check, options] of [
    ["primer-facts-invalid", { taskInputCase: "primer-facts-invalid" }],
    ["primer-id-invalid", { taskInputCase: "primer-id-invalid" }],
    ["pending-origin-invalid", { taskInputCase: "non-codex" }],
    ["pending-state-invalid", { taskInputCase: "pending-state-invalid" }],
    ["pending-envelope-invalid", { taskInputCase: "pending-envelope-invalid" }],
    ["pending-question-invalid", { taskInputCase: "pending-question-invalid" }],
    ["primer-source-mismatch", { wrongSourceMessage: true }]
  ]) {
    const dependencies = fakeDependencies(env, options);
    const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
    assert.equal(result.status, "FAIL", check);
    assert.equal(result.errorCategory, "TASK_ORIGIN_INVALID", check);
    assert.equal(result.failureStage, "task-input", check);
    assert.equal(result.taskInputFailureCheck, check);
    assert.equal(dependencies.current.restartCount, 0);
  }

  const otherStage = fakeDependencies(env, { taskInputCase: "recovered-origin-invalid" });
  const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies: otherStage });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "TASK_ORIGIN_INVALID");
  assert.equal(result.failureStage, "node-restart");
  assert.equal(Object.hasOwn(result, "taskInputFailureCheck"), false);
});

test("task-completion failures expose only fixed states, known error codes, and bounded event counts", async () => {
  const env = liveEnv();
  const known = fakeDependencies(env, { taskCompletionErrorCode: "codex_turn_failed" });
  const knownResult = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies: known });
  assert.equal(knownResult.status, "FAIL");
  assert.equal(knownResult.errorCategory, "SCENARIO_FAILED");
  assert.equal(knownResult.failureStage, "task-completion");
  assert.deepEqual(knownResult.taskCompletionObservation, {
    taskState: "failed",
    executionState: "failed",
    inputState: "answered",
    taskErrorCode: "codex_turn_failed",
    continuationStartingCount: 2,
    continuationStartedCount: 2,
    taskCompletedCount: 0,
    taskFailedCount: 1
  });
  assert.equal(Object.hasOwn(knownResult.taskCompletionObservation, "ErrorMessage"), false);
  assert.equal(Object.hasOwn(knownResult.taskCompletionObservation, "ResultSummary"), false);

  const unknown = fakeDependencies(env, { taskCompletionErrorCode: "private-task-error-code-marker" });
  const unknownResult = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies: unknown });
  assert.equal(unknownResult.taskCompletionObservation.taskErrorCode, "other");
  const serialized = JSON.stringify(unknownResult);
  assert.equal(serialized.includes("private-task-error-code-marker"), false);
  assert.equal(serialized.includes("private-task-failed-payload-marker"), false);
  assert.equal(Object.hasOwn(unknownResult, "taskCompletionObservation"), true);
});

test("startup timeout reports its fixed stage without waiting for the realtime deadline", async () => {
  const originalNow = Date.now;
  let fakeNow = originalNow();
  Date.now = () => fakeNow;
  const env = liveEnv();
  const dependencies = fakeDependencies(env, { stalledRealtime: true });
  let sleepCalls = 0;
  dependencies.sleep = async () => {
    sleepCalls += 1;
    fakeNow += 120_000;
  };
  try {
    const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
    assert.equal(result.status, "FAIL");
    assert.equal(result.errorCategory, "TIMEOUT");
    assert.equal(result.failureStage, "realtime-connect");
    assert.equal(result.realtimeState, "disconnected");
    assert.equal(result.cleaned, true);
    assert.equal(dependencies.current.connectUiClickCount, 1);
    assert.equal(sleepCalls, 1);
  } finally {
    Date.now = originalNow;
  }
});

test("task-input timeout reports only bounded last UI and database state", async () => {
  const originalNow = Date.now;
  const env = liveEnv();
  const runCase = async (taskInputCase) => {
    let fakeNow = originalNow();
    Date.now = () => fakeNow;
    const dependencies = fakeDependencies(env, { taskInputCase });
    dependencies.sleep = async () => { fakeNow += 120_000; };
    const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
    return { result, dependencies };
  };
  try {
    const absent = await runCase("db-absent");
    assert.equal(absent.result.errorCategory, "TIMEOUT");
    assert.equal(absent.result.failureStage, "task-input");
    assert.equal(Object.hasOwn(absent.result, "taskCompletionObservation"), false);
    assert.deepEqual(absent.result.taskInputObservation, {
      uiTaskCount: 1,
      uiInputState: "pending",
      dbTaskCount: 0,
      dbExecutionCount: 0,
      dbInputCount: 0,
      dbApprovalCount: 0,
      taskKind: "absent",
      taskState: "absent",
      executionState: "absent",
      inputState: "absent",
      messageCount: 3,
      codexThreadPresent: false,
      codexTurnPresent: false,
      eventCount: 0,
      delegateToolAdvertised: "unavailable",
      delegateTextResponseCount: "unavailable",
      delegateToolResponseCount: "unavailable",
      delegateSdkCallCount: "unavailable",
      delegateIpcStartCount: "unavailable",
      delegateIpcSuccessCount: "unavailable",
      delegateIpcErrorCount: "unavailable",
      delegateIpcLastErrorCategory: "unavailable",
      lastMessageRole: "user",
      lastMessageInputModality: "typedText",
      lastMessageOutputModality: "absent",
      lastMessageStatus: "completed"
    });

    const uiReady = await runCase("ui-ready");
    assert.equal(uiReady.result.errorCategory, "TIMEOUT");
    assert.deepEqual(uiReady.result.taskInputObservation, {
      uiTaskCount: 1,
      uiInputState: "ready",
      dbTaskCount: 1,
      dbExecutionCount: 1,
      dbInputCount: 1,
      dbApprovalCount: 0,
      taskKind: "codex",
      taskState: "waiting-input",
      executionState: "waiting-input",
      inputState: "pending",
      messageCount: 3,
      codexThreadPresent: true,
      codexTurnPresent: true,
      eventCount: 2,
      delegateToolAdvertised: "unavailable",
      delegateTextResponseCount: "unavailable",
      delegateToolResponseCount: "unavailable",
      delegateSdkCallCount: "unavailable",
      delegateIpcStartCount: "unavailable",
      delegateIpcSuccessCount: "unavailable",
      delegateIpcErrorCount: "unavailable",
      delegateIpcLastErrorCategory: "unavailable",
      lastMessageRole: "user",
      lastMessageInputModality: "typedText",
      lastMessageOutputModality: "absent",
      lastMessageStatus: "completed"
    });

    const terminal = await runCase("terminal");
    assert.equal(terminal.result.errorCategory, "SCENARIO_FAILED");
    assert.equal(terminal.result.failureStage, "task-input");
    assert.equal(Object.hasOwn(terminal.result, "taskInputObservation"), false);

    const nonCodex = await runCase("non-codex");
    assert.equal(nonCodex.result.errorCategory, "TASK_ORIGIN_INVALID");
    assert.equal(nonCodex.result.failureStage, "task-input");
    assert.equal(Object.hasOwn(nonCodex.result, "taskInputObservation"), false);

    const malformed = await runCase("malformed");
    assert.equal(malformed.result.errorCategory, "TIMEOUT");
    assert.deepEqual(malformed.result.taskInputObservation, {
      uiTaskCount: 1,
      uiInputState: "ready",
      dbTaskCount: 1,
      dbExecutionCount: 1,
      dbInputCount: 1,
      dbApprovalCount: 1,
      taskKind: "unknown",
      taskState: "other",
      executionState: "other",
      inputState: "other",
      messageCount: 3,
      codexThreadPresent: true,
      codexTurnPresent: true,
      eventCount: 2,
      delegateToolAdvertised: "unavailable",
      delegateTextResponseCount: "unavailable",
      delegateToolResponseCount: "unavailable",
      delegateSdkCallCount: "unavailable",
      delegateIpcStartCount: "unavailable",
      delegateIpcSuccessCount: "unavailable",
      delegateIpcErrorCount: "unavailable",
      delegateIpcLastErrorCategory: "unavailable",
      lastMessageRole: "user",
      lastMessageInputModality: "typedText",
      lastMessageOutputModality: "absent",
      lastMessageStatus: "completed"
    });
    const output = JSON.stringify(malformed.result);
    for (const marker of [
      "private-worker-kind-marker", "private-task-state-marker", "private-result-marker",
      "private-execution-state-marker", "private-input-state-marker", "private-question-marker",
      "private-event-marker", "private-approval-marker"
    ]) assert.equal(output.includes(marker), false);
    assert.equal(output.includes(threadId), false);
    assert.equal(output.includes(oldTurnId), false);

    const eventOverflow = await runCase("event-overflow");
    assert.equal(eventOverflow.result.errorCategory, "TIMEOUT");
    assert.equal(eventOverflow.result.taskInputObservation.eventCount, 128);
    assert.equal(eventOverflow.result.taskInputObservation.codexThreadPresent, true);
    assert.equal(eventOverflow.result.taskInputObservation.codexTurnPresent, true);
    assert.equal(JSON.stringify(eventOverflow.result).includes("private-event-marker"), false);

    const ipcValues = await runCase("ipc-values");
    assert.deepEqual({
      delegateIpcStartCount: ipcValues.result.taskInputObservation.delegateIpcStartCount,
      delegateIpcSuccessCount: ipcValues.result.taskInputObservation.delegateIpcSuccessCount,
      delegateIpcErrorCount: ipcValues.result.taskInputObservation.delegateIpcErrorCount,
      delegateIpcLastErrorCategory: ipcValues.result.taskInputObservation.delegateIpcLastErrorCategory
    }, {
      delegateIpcStartCount: 2,
      delegateIpcSuccessCount: 0,
      delegateIpcErrorCount: 128,
      delegateIpcLastErrorCategory: "forbidden"
    });
    assert.equal(ipcValues.result.taskInputObservation.delegateToolAdvertised, 1);
    assert.equal(ipcValues.result.taskInputObservation.delegateTextResponseCount, 2);
    assert.equal(ipcValues.result.taskInputObservation.delegateToolResponseCount, 0);
    assert.equal(ipcValues.result.taskInputObservation.delegateSdkCallCount, 0);
    const ipcMalicious = await runCase("ipc-malicious");
    assert.deepEqual({
      delegateIpcStartCount: ipcMalicious.result.taskInputObservation.delegateIpcStartCount,
      delegateIpcSuccessCount: ipcMalicious.result.taskInputObservation.delegateIpcSuccessCount,
      delegateIpcErrorCount: ipcMalicious.result.taskInputObservation.delegateIpcErrorCount,
      delegateIpcLastErrorCategory: ipcMalicious.result.taskInputObservation.delegateIpcLastErrorCategory
    }, {
      delegateIpcStartCount: "unavailable",
      delegateIpcSuccessCount: "unavailable",
      delegateIpcErrorCount: "unavailable",
      delegateIpcLastErrorCategory: "unknown"
    });
    const ipcMaliciousOutput = JSON.stringify(ipcMalicious.result);
    for (const marker of [
      "private-ipc-start-marker", "private-ipc-success-marker", "private-ipc-error-marker",
      "private-ipc-category-marker"
    ]) assert.equal(ipcMaliciousOutput.includes(marker), false);

    const enumMessages = await runCase("message-enums");
    assert.deepEqual({
      lastMessageRole: enumMessages.result.taskInputObservation.lastMessageRole,
      lastMessageInputModality: enumMessages.result.taskInputObservation.lastMessageInputModality,
      lastMessageOutputModality: enumMessages.result.taskInputObservation.lastMessageOutputModality,
      lastMessageStatus: enumMessages.result.taskInputObservation.lastMessageStatus
    }, {
      lastMessageRole: "assistant",
      lastMessageInputModality: "absent",
      lastMessageOutputModality: "text",
      lastMessageStatus: "completed"
    });
    const emptyMessages = await runCase("message-empty");
    assert.deepEqual({
      lastMessageRole: emptyMessages.result.taskInputObservation.lastMessageRole,
      lastMessageInputModality: emptyMessages.result.taskInputObservation.lastMessageInputModality,
      lastMessageOutputModality: emptyMessages.result.taskInputObservation.lastMessageOutputModality,
      lastMessageStatus: emptyMessages.result.taskInputObservation.lastMessageStatus
    }, {
      lastMessageRole: "absent",
      lastMessageInputModality: "absent",
      lastMessageOutputModality: "absent",
      lastMessageStatus: "absent"
    });
    const maliciousMessages = await runCase("message-malicious");
    assert.deepEqual({
      lastMessageRole: maliciousMessages.result.taskInputObservation.lastMessageRole,
      lastMessageInputModality: maliciousMessages.result.taskInputObservation.lastMessageInputModality,
      lastMessageOutputModality: maliciousMessages.result.taskInputObservation.lastMessageOutputModality,
      lastMessageStatus: maliciousMessages.result.taskInputObservation.lastMessageStatus
    }, {
      lastMessageRole: "unknown",
      lastMessageInputModality: "unknown",
      lastMessageOutputModality: "unknown",
      lastMessageStatus: "unknown"
    });
    const maliciousOutput = JSON.stringify(maliciousMessages.result);
    for (const marker of [
      "private-message-role-marker", "private-input-modality-marker",
      "private-output-modality-marker", "private-message-status-marker"
    ]) assert.equal(maliciousOutput.includes(marker), false);
    for (const result of [absent.result, uiReady.result, terminal.result, nonCodex.result, malformed.result]) {
      assert.equal(result.cleaned, true);
    }
  } finally {
    Date.now = originalNow;
  }
});

test("realtime startup states wait or connect once and fail fast on error", async () => {
  const originalNow = Date.now;
  let fakeNow = originalNow();
  Date.now = () => fakeNow;
  const env = liveEnv();
  const runSequence = async (realtimeSequence) => {
    const dependencies = fakeDependencies(env, { realtimeSequence });
    let sleepCalls = 0;
    dependencies.sleep = async () => {
      sleepCalls += 1;
      fakeNow += 120_000;
    };
    const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
    return { result, dependencies, sleepCalls };
  };
  try {
    const connected = await runSequence(["connected"]);
    assert.equal(connected.result.status, "PASS", JSON.stringify(connected.result));
    assert.equal(connected.dependencies.current.connectUiClickCount, 0);
    assert.equal(connected.dependencies.current.realtimeReadCount, 2);
    assert.equal(connected.sleepCalls, 0);

    const connecting = await runSequence(["connecting", "connected"]);
    assert.equal(connecting.result.status, "PASS", JSON.stringify(connecting.result));
    assert.equal(connecting.dependencies.current.connectUiClickCount, 0);
    assert.equal(connecting.dependencies.current.realtimeReadCount, 3);
    assert.equal(connecting.sleepCalls, 0);

    const disconnected = await runSequence(["disconnected", "connected"]);
    assert.equal(disconnected.result.status, "PASS", JSON.stringify(disconnected.result));
    assert.equal(disconnected.dependencies.current.connectUiClickCount, 1);
    assert.equal(disconnected.dependencies.current.realtimeReadCount, 3);
    assert.equal(disconnected.sleepCalls, 0);

    const initialError = await runSequence(["error"]);
    assert.equal(initialError.result.errorCategory, "REALTIME_UNAVAILABLE");
    assert.equal(initialError.result.failureStage, "realtime-connect");
    assert.equal(initialError.result.realtimeState, "error");
    assert.equal(initialError.dependencies.current.connectUiClickCount, 0);
    assert.equal(initialError.dependencies.current.noTaskFactsReads ?? 0, 0);
    assert.equal(initialError.sleepCalls, 0);

    const afterClickError = await runSequence(["disconnected", "error"]);
    assert.equal(afterClickError.result.errorCategory, "REALTIME_UNAVAILABLE");
    assert.equal(afterClickError.result.failureStage, "realtime-connect");
    assert.equal(afterClickError.result.realtimeState, "error");
    assert.equal(afterClickError.dependencies.current.connectUiClickCount, 1);
    assert.equal(afterClickError.dependencies.current.noTaskFactsReads, 1);
    assert.equal(afterClickError.sleepCalls, 0);

  } finally {
    Date.now = originalNow;
  }
});

test("gaps mode stops on realtime error during catch-up, cold-start, and continuity", async () => {
  const env = liveEnv();
  for (const [realtimeSequence, failureStage] of [
    [["connected", "connected", "error"], "signalr-catch-up"],
    [["connected", "connected", "connected", "error"], "cold-start"],
    [["connected", "connected", "connected", "connected", "error"], "cold-start"]
  ]) {
    const dependencies = fakeDependencies(env, { gapsMode: true, realtimeSequence });
    const result = await runTargetedGaps({
      argv: ["--run-targeted-gaps"], env, dependencies
    });
    assert.equal(result.errorCategory, "REALTIME_UNAVAILABLE", JSON.stringify(result));
    assert.equal(result.failureStage, failureStage);
    assert.equal(result.realtimeState, "error");
    assert.equal(result.cleaned, true);
    assert.equal(dependencies.current.sleepCount ?? 0, 0);
  }
});

test("preexisting UI task fails at initial-state stage", async () => {
  const dependencies = fakeDependencies(liveEnv(), { preexistingUiTask: true });
  const result = await runTargetedI({ argv: ["--run-targeted-i"], env: liveEnv(), dependencies });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "PREEXISTING_TASK");
  assert.equal(result.failureStage, "initial-state");
  assert.equal(result.cleaned, true);
});

test("persisted failed or cancelled tasks stop polling with generic safe category", async () => {
  const dependencies = fakeDependencies(liveEnv(), { terminalFailure: true });
  const result = await runTargetedI({ argv: ["--run-targeted-i"], env: liveEnv(), dependencies });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "SCENARIO_FAILED");
  assert.equal(result.cleaned, true);
  assert.equal(dependencies.current.sleepCount ?? 0, 0);
  assert.equal(JSON.stringify(result).includes("CODEX_PENDING_INTERACTION_NOT_RESUMABLE"), false);
});

test("duplicate completion is a fixed failure and still cleans the owned session", async () => {
  const dependencies = fakeDependencies(liveEnv(), { duplicate: true });
  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env: liveEnv(),
    dependencies
  });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "UNEXPECTED_DUPLICATE");
  assert.equal(result.deviceNodeRestarts, 1);
  assert.equal(result.cleaned, true);
  assert.equal(dependencies.current.restartCount, 1);
  assert.equal(dependencies.current.finishCount, 1);
  assert.equal(JSON.stringify(result).includes(nonce), false);
});

test("a cleaned but non-FINISHED budget result cannot preserve a scenario pass", async () => {
  const dependencies = fakeDependencies(liveEnv());
  dependencies.session.finish = async () => {
    dependencies.current.finishCount += 1;
    return { status: "LIVE_BUDGET_EXHAUSTED", cleaned: true };
  };
  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env: liveEnv(),
    dependencies
  });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "BUDGET_EXHAUSTED");
  assert.equal(result.cleaned, true);
  assert.equal(result.normalQuitCompleted, false);
});

test("Desktop close errors fail the scenario while session cleanup still completes", async () => {
  const dependencies = fakeDependencies(liveEnv());
  dependencies.page.close = async () => { throw new Error("private websocket URL"); };
  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env: liveEnv(),
    dependencies
  });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "CLEANUP_FAILED");
  assert.equal(result.failureStage, "cleanup");
  assert.equal(result.cleaned, true);
  assert.equal(dependencies.current.finishCount, 1);
  assert.equal(JSON.stringify(result).includes("private websocket URL"), false);
});

test("private preparation errors do not expose raw provider or process text", async () => {
  const dependencies = fakeDependencies(liveEnv(), {
    prepareError: Object.assign(new Error("credential-bearing private path /secret"), { code: "UNKNOWN_PRIVATE_ERROR" })
  });
  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env: liveEnv(),
    dependencies
  });
  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "SCENARIO_FAILED");
  assert.equal(result.failureStage, "prepare");
  assert.equal(result.cleaned, true);
  assert.equal(dependencies.current.finishCount, 1);
  assert.equal(JSON.stringify(result).includes("credential-bearing"), false);
  assert.equal(JSON.stringify(result).includes("/secret"), false);
});

test("fixed UI counts normalize text and SQLite null-prototype rows are copied safely", () => {
  assert.equal(normalizeFixedUiValue("phase9b-task-count", "3"), 3);
  assert.equal(normalizeFixedUiValue("phase9b-message-count", "0"), 0);
  assert.equal(normalizeFixedUiValue("phase9b-delegate-ipc-start-count", "128"), 128);
  assert.equal(normalizeFixedUiValue("phase9b-delegate-ipc-start-count", "129"), "unavailable");
  assert.equal(normalizeFixedUiValue("phase9b-delegate-ipc-success-count", "sensitive-count-marker"), "unavailable");
  assert.equal(normalizeFixedUiValue("phase9b-delegate-ipc-last-error-category", "forbidden"), "forbidden");
  assert.equal(normalizeFixedUiValue("phase9b-delegate-ipc-last-error-category", "sensitive-category-marker"), "unknown");
  assert.equal(normalizeFixedUiValue("phase9b-delegate-ipc-last-error-category", ""), "unavailable");
  assert.equal(normalizeFixedUiValue("phase9b-user-input-status", "pending"), "pending");
  const row = Object.assign(Object.create(null), { EventType: "task.completed", Sequence: 4 });
  const copied = copySqliteRows([row]);
  assert.deepEqual(copied, [{ EventType: "task.completed", Sequence: 4 }]);
  assert.equal(Object.getPrototypeOf(copied[0]), Object.prototype);
});

test("controlled alpha form supports the fixed select and text input variants only", () => {
  class SelectControl {
    constructor(values) {
      this.options = values.map((value) => ({ value }));
      this.disabled = false;
      this._value = "";
      this.events = [];
    }
    get value() { return this._value; }
    set value(value) { this._value = value; }
    dispatchEvent(event) { this.events.push(event.type); return true; }
  }
  class TextControl {
    constructor() {
      this.type = "text";
      this.maxLength = 4_000;
      this.disabled = false;
      this._value = "";
      this.events = [];
    }
    get value() { return this._value; }
    set value(value) { this._value = value; }
    dispatchEvent(event) { this.events.push(event.type); return true; }
  }
  const formFor = (selects, inputs, textareas = []) => ({
    querySelectorAll(selector) {
      if (selector === "select") return selects;
      if (selector === "input") return inputs;
      if (selector === "textarea") return textareas;
      return [];
    }
  });
  const select = new SelectControl(["", "alpha", "beta"]);
  assert.equal(selectControlledAlpha(formFor([select], [])), true);
  assert.equal(select.value, "alpha");
  assert.deepEqual(select.events, ["input", "change"]);

  const input = new TextControl();
  assert.equal(selectControlledAlpha(formFor([], [input])), true);
  assert.equal(input.value, "alpha");
  assert.deepEqual(input.events, ["input", "change"]);

  const unsafeInput = new TextControl();
  unsafeInput.maxLength = 20;
  assert.equal(selectControlledAlpha(formFor([], [unsafeInput])), false);
  assert.equal(unsafeInput.value, "");
});

test("the pinned Other-shaped question is accepted only with exact alpha/beta options", () => {
  assert.equal(validQuestion(questionJson(true)), true);
  assert.equal(validQuestion(questionJson(true, "gamma")), false);
  assert.equal(validQuestion(questionJson(true, "beta", true)), false);
});

test("continuation audit accepts exactly one matching start and completion", () => {
  const input = { Id: inputId, ThreadId: threadId, TurnId: oldTurnId };
  const execution = { CodexThreadId: threadId, CodexTurnId: newTurnId };
  const audit = { continuationInputId: inputId, threadId, previousTurnId: oldTurnId };
  const events = [
    { EventType: "codex.turn.starting", PayloadJson: "{}" },
    { EventType: "codex.turn.started", PayloadJson: "{}" },
    {
      EventType: "codex.turn.starting",
      ClientEventId: "codex-continuation-starting:" + inputId.replaceAll("-", ""),
      PayloadJson: JSON.stringify({ ...audit, newTurnId: null })
    },
    { EventType: "codex.turn.started", PayloadJson: JSON.stringify({ ...audit, newTurnId }) },
    { EventType: "task.completed" }
  ];
  assert.equal(validateContinuationAudit(events, input, execution), true);
  assert.equal(validateContinuationAudit([...events, { EventType: "task.completed" }], input, execution), false);
  assert.equal(validateContinuationAudit(events, input, { ...execution, CodexTurnId: oldTurnId }), false);
  const addPayloadField = (eventIndex, key, value) => events.map((event, index) => index === eventIndex
    ? { ...event, PayloadJson: JSON.stringify({ ...JSON.parse(event.PayloadJson), [key]: value }) }
    : event);
  assert.equal(validateContinuationAudit(addPayloadField(2, "question", "private question"), input, execution), false);
  assert.equal(validateContinuationAudit(addPayloadField(3, "answer", "alpha"), input, execution), false);
  assert.equal(validateContinuationAudit(addPayloadField(2, "newTurnId", newTurnId), input, execution), false);
});

test("one task budget and one retry budget are passed to the existing admission/session seam", async () => {
  const env = liveEnv();
  const dependencies = fakeDependencies(env);
  const originalCreate = dependencies.createSession;
  dependencies.createSession = (options) => {
    assert.deepEqual(options.budgetOptions, { codexTasks: 1, retries: 1 });
    return originalCreate(options);
  };
  const result = await runTargetedI({ argv: ["--run-targeted-i"], env, dependencies });
  assert.equal(result.status, "PASS");
});

test("owned Desktop capture tracks only the exact executable and normal quit uses the fixed JXA request", async () => {
  const executable = "/Applications/Jarvis.app/Contents/MacOS/Jarvis";
  const calls = [];
  const children = [];
  const capture = createDesktopProcessCapture(executable, (command, args, options) => {
    calls.push({ command, args, options });
    const child = { pid: 90_000 + children.length, exitCode: null, signalCode: null };
    children.push(child);
    return child;
  });
  const apiChild = capture.spawnProcess("/private/tmp/Jarvis.Api", [], {});
  assert.equal(capture.getCurrent(), null);
  const desktopChild = capture.spawnProcess(executable, ["--phase9b-live"], {});
  const owned = capture.getCurrent();
  assert.equal(owned.pid, desktopChild.pid);
  assert.equal(owned.executable, executable);
  assert.equal(owned.isRunning(), true);
  let invocation;
  const accepted = await terminateOwnedDesktopNormally(owned, executable,
    (file, args, options, callback) => {
      invocation = { file, args, options };
      callback(null, "TERMINATE_REQUESTED\n", "");
    }, "darwin");
  assert.equal(accepted, true);
  assert.equal(invocation.file, "/usr/bin/osascript");
  assert.equal(invocation.args[0], "-l");
  assert.equal(invocation.args[1], "JavaScript");
  let quitRequests = 0;
  const application = {
    executableURL: { path: executable },
    get terminate() { quitRequests += 1; return true; }
  };
  const run = runInNewContext(invocation.args[3] + ";run", {
    ObjC: { import() {}, unwrap: (value) => value },
    $: { NSRunningApplication: { runningApplicationWithProcessIdentifier: (pid) => pid === owned.pid ? application : null } }
  });
  assert.equal(run([String(owned.pid), "/Applications/Other.app"]), "IDENTITY_MISMATCH");
  assert.equal(run([String(owned.pid), executable]), "TERMINATE_REQUESTED");
  assert.equal(quitRequests, 1);
  assert.equal(invocation.args[4], String(desktopChild.pid));
  assert.equal(invocation.args[5], executable);
  let rejectedCall = false;
  assert.equal(await terminateOwnedDesktopNormally(owned, "/Applications/Other.app", () => { rejectedCall = true; }, "darwin"), false);
  assert.equal(rejectedCall, false);
  assert.equal(calls.length, 2);
  assert.equal(apiChild.exitCode, null);
});

test("fixed SignalR bridge results and realtime-session phases reject unknown state", () => {
  assert.equal(normalizeSignalRBridgeValue("pause", "paused"), "paused");
  assert.equal(normalizeSignalRBridgeValue("resume", "connected"), "connected");
  assert.equal(normalizeSignalRBridgeValue("state", "reconnecting"), "reconnecting");
  assert.throws(() => normalizeSignalRBridgeValue("state", "private error text"), { code: "UI_OPERATION_UNAVAILABLE" });
  const rows = [
    { Id: "11111111-1111-4111-8111-111111111111", ConversationId: conversationId.toUpperCase(), Status: 2, StartedAtMs: 0, EndedAtMs: 40_000 },
    { Id: "22222222-2222-4222-8222-222222222222", ConversationId: conversationId, Status: 1, StartedAtMs: 40_000, EndedAtMs: null }
  ];
  assert.equal(validateRealtimeSessions(rows, conversationId, "rotated"), true);
  assert.equal(validateRealtimeSessions(rows.map((row) => ({ ...row, Status: row.Status === 1 ? 3 : 2 })), conversationId, "rotated"), false);
  assert.equal(validateRealtimeSessions(rows.map((row) => ({ ...row, EndedAtMs: row.Status === 2 ? 39_999 : null })), conversationId, "rotated"), false);
  assert.equal(validateRealtimeSessions(rows, conversationId, "connected"), false);
});

test("targeted startup waits for the owned debugger target and mounted fixed UI state", async () => {
  const env = liveEnv();
  const appDocumentUrl = "file:///private/tmp/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html";
  const dependencies = fakeDependencies(env);
  delete dependencies.connectDesktop;
  const attempts = [];
  const debuggerUrls = [];
  const observedValues = [];
  let evaluationCount = 0;
  dependencies.fetchImpl = async (url) => {
    attempts.push(url);
    if (attempts.length === 1) {
      throw Object.assign(new TypeError("fetch failed"), {
        cause: Object.assign(new Error("connection refused"), { code: "ECONNREFUSED" })
      });
    }
    return {
      ok: true,
      async json() {
        const target = {
          type: "page",
          webSocketDebuggerUrl: "ws://127.0.0.1:45678/devtools/page/owned_1"
        };
        if (attempts.length === 2) return [];
        return [attempts.length === 3 ? { ...target, url: "" }
          : attempts.length === 4 ? { ...target, url: "about:blank" }
            : { ...target, url: appDocumentUrl }];
      }
    };
  };
  dependencies.WebSocketImpl = class StartupSocket {
    constructor(url) {
      debuggerUrls.push(url);
      this.readyState = 1;
      this.listeners = new Map();
    }
    addEventListener(type, listener) {
      const listeners = this.listeners.get(type) ?? [];
      listeners.push(listener);
      this.listeners.set(type, listeners);
    }
    send(serialized) {
      const command = JSON.parse(serialized);
      let result = {};
      if (command.method === "Runtime.evaluate") {
        evaluationCount += 1;
        const expression = command.params.expression;
        const testId = [
          "phase9b-app-status", "phase9b-realtime-status", "phase9b-task-count"
        ].find((id) => expression.includes(JSON.stringify(id)));
        const value = evaluationCount <= 3 ? ""
          : testId === "phase9b-app-status" ? "ready"
            : testId === "phase9b-realtime-status" ? "disconnected" : 0;
        observedValues.push(value);
        result = { result: { type: typeof value, value } };
      }
      queueMicrotask(() => {
        for (const listener of this.listeners.get("message") ?? []) {
          listener({ data: JSON.stringify({ id: command.id, result }) });
        }
      });
    }
    close() { this.readyState = 3; }
  };
  dependencies.sleep = async () => {};
  dependencies.session.observe = async () => {
    throw new Error("stop after the initial desktop read");
  };

  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env,
    dependencies
  });

  assert.equal(result.status, "FAIL");
  assert.equal(result.errorCategory, "SCENARIO_FAILED");
  assert.equal(result.cleaned, true);
  assert.deepEqual(attempts, Array(5).fill("http://127.0.0.1:45678/json/list"));
  assert.deepEqual(debuggerUrls, ["ws://127.0.0.1:45678/devtools/page/owned_1"]);
  assert.deepEqual(observedValues.slice(0, 6), ["", "", "", "ready", "disconnected", 0]);
  assert.equal(dependencies.current.finishCount, 1);
});

test("debugger readiness retries only until its startup deadline", async () => {
  const env = liveEnv();
  const dependencies = fakeDependencies(env);
  delete dependencies.connectDesktop;
  dependencies.debuggerTimeoutMs = 25;
  let fetchCount = 0;
  dependencies.fetchImpl = async () => {
    fetchCount += 1;
    return { ok: true, async json() { return []; } };
  };
  dependencies.sleep = async (ms) => await new Promise((resolvePromise) =>
    setTimeout(resolvePromise, Math.min(ms, 5)));

  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env,
    dependencies
  });

  assert.equal(result.errorCategory, "DESKTOP_DEBUGGER_UNAVAILABLE");
  assert.equal(result.cleaned, true);
  assert.ok(fetchCount > 1 && fetchCount < 10, String(fetchCount));
});

test("debugger readiness honors cancellation during transient retry wait", async () => {
  const env = liveEnv();
  const dependencies = fakeDependencies(env);
  delete dependencies.connectDesktop;
  const controller = new AbortController();
  let fetchCount = 0;
  dependencies.fetchImpl = async () => {
    fetchCount += 1;
    throw Object.assign(new TypeError("fetch failed"), {
      cause: Object.assign(new Error("connection refused"), { code: "ECONNREFUSED" })
    });
  };
  dependencies.sleep = async () => controller.abort();

  const result = await runTargetedI({
    argv: ["--run-targeted-i"],
    env,
    signal: controller.signal,
    dependencies
  });

  assert.equal(result.errorCategory, "INTERRUPTED");
  assert.equal(result.cleaned, true);
  assert.equal(fetchCount, 1);

  const jsonEnv = liveEnv();
  const jsonDependencies = fakeDependencies(jsonEnv);
  delete jsonDependencies.connectDesktop;
  const jsonController = new AbortController();
  jsonDependencies.fetchImpl = async () => ({
    ok: true,
    async json() {
      jsonController.abort();
      throw new Error("body read stopped");
    }
  });
  const jsonResult = await runTargetedI({
    argv: ["--run-targeted-i"],
    env: jsonEnv,
    signal: jsonController.signal,
    dependencies: jsonDependencies
  });
  assert.equal(jsonResult.errorCategory, "INTERRUPTED");
  assert.equal(jsonResult.cleaned, true);
});

test("debugger rejects unknown, foreign, multiple, and malformed targets without retry", async () => {
  const appDocumentUrl = "file:///private/tmp/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html";
  const cases = [
    { name: "unknown target", payload: [{ type: "worker" }] },
    { name: "foreign endpoint", payload: [{
      type: "page", url: appDocumentUrl, webSocketDebuggerUrl: "ws://127.0.0.1:45679/devtools/page/foreign"
    }] },
    { name: "foreign document on owned port", payload: [{
      type: "page", url: "file:///private/tmp/foreign.html",
      webSocketDebuggerUrl: "ws://127.0.0.1:45678/devtools/page/owned"
    }] },
    { name: "multiple targets", payload: [
      { type: "page", url: appDocumentUrl, webSocketDebuggerUrl: "ws://127.0.0.1:45678/devtools/page/owned" },
      { type: "worker" }
    ] },
    { name: "non-array payload", payload: { type: "page" } },
    { name: "malformed payload", malformed: true }
  ];

  for (const unsafe of cases) {
    const env = liveEnv();
    const dependencies = fakeDependencies(env);
    delete dependencies.connectDesktop;
    let fetchCount = 0;
    let socketCount = 0;
    dependencies.fetchImpl = async () => {
      fetchCount += 1;
      return {
        ok: true,
        async json() {
          if (unsafe.malformed) throw new Error("malformed private payload");
          return unsafe.payload;
        }
      };
    };
    dependencies.WebSocketImpl = class {
      constructor() { socketCount += 1; }
    };

    const result = await runTargetedI({
      argv: ["--run-targeted-i"],
      env,
      dependencies
    });

    assert.equal(result.errorCategory, "DESKTOP_DEBUGGER_UNAVAILABLE", unsafe.name);
    assert.equal(result.cleaned, true, unsafe.name);
    assert.equal(fetchCount, 1, unsafe.name);
    assert.equal(socketCount, 0, unsafe.name);
  }
});

test("debugger CDP commands remain usable after startup readiness deadline", async () => {
  const originalNow = Date.now;
  let currentNow = originalNow();
  Date.now = () => currentNow;
  let page;
  try {
    class ReadySocket {
      constructor() {
        this.readyState = 1;
        this.listeners = new Map();
      }
      addEventListener(type, listener) {
        const listeners = this.listeners.get(type) ?? [];
        listeners.push(listener);
        this.listeners.set(type, listeners);
      }
      send(serialized) {
        const command = JSON.parse(serialized);
        let result = {};
        if (command.method === "Runtime.evaluate") {
          const testId = [
            "phase9b-app-status", "phase9b-realtime-status", "phase9b-task-count"
          ].find((id) => command.params.expression.includes(JSON.stringify(id)));
          const value = testId === "phase9b-app-status" ? "ready"
            : testId === "phase9b-realtime-status" ? "disconnected" : 0;
          result = { result: { type: typeof value, value } };
        }
        queueMicrotask(() => {
          for (const listener of this.listeners.get("message") ?? []) {
            listener({ data: JSON.stringify({ id: command.id, result }) });
          }
        });
      }
      close() { this.readyState = 3; }
    }
    page = await connectDesktopDebugger(45678, {
      fetchImpl: async () => ({
        ok: true,
        async json() {
          return [{
            type: "page",
            url: "file:///private/tmp/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html",
            webSocketDebuggerUrl: "ws://127.0.0.1:45678/devtools/page/owned_1"
          }];
        }
      }),
      WebSocketImpl: ReadySocket
    }, undefined, "file:///private/tmp/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html");
    currentNow += 10_001;
    assert.equal(await page.readTestId("phase9b-app-status"), "ready");
  } finally {
    page?.close();
    Date.now = originalNow;
  }
});
test("debugger retry budget ignores a backward wall-clock jump", async () => {
  const originalNow = Date.now;
  let wallClock = 1_000;
  Date.now = () => wallClock;
  const controller = new AbortController();
  const requestedDelays = [];
  try {
    const connecting = connectDesktopDebugger(45678, {
      debuggerTimeoutMs: 25,
      fetchImpl: async () => ({ ok: true, async json() { return []; } }),
      WebSocketImpl: class {},
      sleep: async (ms) => {
        requestedDelays.push(ms);
        controller.abort();
      }
    }, controller.signal, "file:///Applications/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html");
    wallClock -= 60_000;
    await assert.rejects(connecting, { code: "INTERRUPTED" });
    assert.equal(requestedDelays.length, 1);
    assert.ok(requestedDelays[0] <= 25, String(requestedDelays[0]));
  } finally {
    Date.now = originalNow;
  }
});

test("database facts keep multi-task summaries bounded and expose only selected metadata details", async () => {
  const directory = await mkdtemp(join(tmpdir(), "phase9b-facts-"));
  const databasePath = join(directory, "jarvis.db");
  const db = new DatabaseSync(databasePath);
  const selectedTaskId = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
  const secondTaskId = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
  const selectedExecutionId = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";
  const selectedInputId = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee";
  const selectedApprovalId = "ffffffff-ffff-4fff-8fff-ffffffffffff";
  const conversation = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
  const markerText = "private-message-body-marker";
  const markerNotification = "private-notification-body-marker";
  const markerInitialEvent = "private-initial-event-payload-marker";
  const continuationStartPayload = JSON.stringify({
    continuationInputId: selectedInputId,
    threadId: "thread-fixed",
    previousTurnId: "turn-before",
    newTurnId: null
  });
  const continuationDonePayload = JSON.stringify({
    continuationInputId: selectedInputId,
    threadId: "thread-fixed",
    previousTurnId: "turn-before",
    newTurnId: "turn-after"
  });
  try {
    db.exec(`
      CREATE TABLE Conversations (Id TEXT PRIMARY KEY);
      CREATE TABLE RealtimeSessions (Id TEXT, ConversationId TEXT, Status INTEGER, StartedAtMs INTEGER, EndedAtMs INTEGER);
      CREATE TABLE Messages (Id TEXT, ClientRequestId TEXT, ConversationId TEXT, RealtimeSessionId TEXT,
        Sequence INTEGER, Role INTEGER, InputModality INTEGER, OutputModality INTEGER, Status INTEGER, Text TEXT);
      CREATE TABLE Tasks (Id TEXT, ConversationId TEXT, CreatedByMessageId TEXT, WorkerKind INTEGER, Status INTEGER,
        ErrorCode TEXT, CapabilityEnvelopeJson TEXT, ResultSummary TEXT, CreatedAtMs INTEGER);
      CREATE TABLE Devices (Id TEXT PRIMARY KEY, Status INTEGER, LastSeenAtMs INTEGER);
      CREATE TABLE TaskExecutions (Id TEXT, TaskId TEXT, WorkerKind INTEGER, Status INTEGER, CodexThreadId TEXT,
        CodexTurnId TEXT, ArtifactManifestJson TEXT, StartedAtMs INTEGER, DeviceId TEXT);
      CREATE TABLE TaskUserInputRequests (Id TEXT, TaskId TEXT, ExecutionId TEXT, RequestId TEXT, ThreadId TEXT,
        TurnId TEXT, QuestionsJson TEXT, AnswersJson TEXT, Status INTEGER, CreatedAtMs INTEGER, RequestIdIsString INTEGER);
      CREATE TABLE TaskEvents (TaskId TEXT, EventType TEXT, ClientEventId TEXT, PayloadJson TEXT, Sequence INTEGER);
      CREATE TABLE Approvals (Id TEXT, TaskId TEXT, ExecutionId TEXT, Kind INTEGER, Status INTEGER, Scope INTEGER,
        RequestedActionJson TEXT, CreatedAtMs INTEGER);
      CREATE TABLE Notifications (Id TEXT, TaskId TEXT, Type TEXT, Status INTEGER, ApprovalId TEXT,
        Body TEXT, CreatedAtMs INTEGER);
      INSERT INTO Conversations VALUES ('${conversation}');
      INSERT INTO RealtimeSessions VALUES ('11111111-1111-4111-8111-111111111111','${conversation}',1,10,NULL);
    `);
    const insertTask = db.prepare("INSERT INTO Tasks VALUES (?,?,?,?,?,?,?,?,?)");
    const envelope = JSON.stringify({ readFiles: true, writeFiles: false, runCommands: false, network: false, allowedRoots: [allowedRoot] });
    insertTask.run(selectedTaskId, conversation, "11111111-1111-4111-8111-111111111112", 2, 7, "codex_turn_failed", envelope, "private result summary", 10);
    insertTask.run(secondTaskId, conversation, "11111111-1111-4111-8111-111111111113", 1, 7, null, null, "other private result", 20);
    db.prepare("INSERT INTO Messages VALUES (?,?,?,?,?,?,?,?,?,?)").run(
      "11111111-1111-4111-8111-111111111112", "client-request-user", conversation,
      "11111111-1111-4111-8111-111111111111", 1, 0, 1, null, 2, markerText
    );
    db.prepare("INSERT INTO Messages VALUES (?,?,?,?,?,?,?,?,?,?)").run(
      "11111111-1111-4111-8111-111111111114", null, conversation,
      "11111111-1111-4111-8111-111111111111", 2, 1, null, 1, 2, markerText
    );
    const executorId = "aaaaaaaa-1111-4111-8111-111111111111";
    const insertDevice = db.prepare("INSERT INTO Devices VALUES (?,?,?)");
    insertDevice.run(executorId, 0, 75);
    insertDevice.run("aaaaaaaa-2222-4222-8222-222222222222", 0, 900);
    db.prepare("INSERT INTO TaskExecutions VALUES (?,?,?,?,?,?,?,?,?)").run(
      selectedExecutionId, selectedTaskId, 2, 4, "thread-fixed", "turn-after",
      JSON.stringify([{ Path: allowedRoot + "/result.txt", Size: 4, Sha256: "a".repeat(64) }]), 30, executorId
    );
    db.prepare("INSERT INTO TaskUserInputRequests VALUES (?,?,?,?,?,?,?,?,?,?,?)").run(
      selectedInputId, selectedTaskId, selectedExecutionId, "request-fixed", "thread-fixed", "turn-before",
      questionJson(), JSON.stringify({ choice: { answers: ["alpha"] } }), 1, 40, 1
    );
    db.prepare("INSERT INTO TaskEvents VALUES (?,?,?,?,?)").run(
      selectedTaskId, "codex.turn.starting", "initial-start", JSON.stringify({ note: markerInitialEvent }), 1
    );
    db.prepare("INSERT INTO TaskEvents VALUES (?,?,?,?,?)").run(
      selectedTaskId, "codex.turn.starting",
      "codex-continuation-starting:" + selectedInputId.replaceAll("-", ""), continuationStartPayload, 2
    );
    db.prepare("INSERT INTO TaskEvents VALUES (?,?,?,?,?)").run(
      selectedTaskId, "codex.turn.started", "continuation-started", continuationDonePayload, 3
    );
    db.prepare("INSERT INTO TaskEvents VALUES (?,?,?,?,?)").run(
      selectedTaskId, "task.completed", "completed", null, 4
    );
    db.prepare("INSERT INTO TaskEvents VALUES (?,?,?,?,?)").run(
      secondTaskId, "task.succeeded", null, "private-responses-event", 1
    );
    db.prepare("INSERT INTO TaskEvents VALUES (?,?,?,?,?)").run(
      selectedTaskId, "task.failed", "failed", "private-task-failed-payload-marker", 5
    );
    db.prepare("INSERT INTO TaskEvents VALUES (?,?,?,?,?)").run(
      selectedTaskId, "task.cancellationRequested", "cancel", "private-cancel-payload", 6
    );
    db.prepare("INSERT INTO Approvals VALUES (?,?,?,?,?,?,?,?)").run(
      selectedApprovalId, selectedTaskId, selectedExecutionId, 1, 0, 0,
      JSON.stringify({ operation: "write", path: allowedRoot + "/result.txt" }), 50
    );
    db.prepare("INSERT INTO Notifications VALUES (?,?,?,?,?,?,?)").run(
      "22222222-2222-4222-8222-222222222222", selectedTaskId, "approval.requested", 0,
      selectedApprovalId, markerNotification, 60
    );
    db.close();

    const summary = await readDatabaseFacts({ databasePath, conversationId: conversation });
    assert.deepEqual(summary.tasks.map((task) => task.Id), [selectedTaskId, secondTaskId]);
    assert.deepEqual(Object.keys(summary.tasks[0]).sort(), [
      "ConversationId", "CreatedByMessageId", "Id", "Status", "WorkerKind"
    ]);
    assert.deepEqual(summary.executions, []);
    assert.deepEqual(summary.inputs, []);
    assert.deepEqual(summary.approvals, []);
    assert.equal(summary.notifications.length, 1);
    assert.equal(summary.notifications[0].ApprovalId, selectedApprovalId);
    assert.deepEqual(summary.normalizedMessages.map((message) => [message.Role, message.Sequence, message.IsTypedSubmission]), [
      [0, 1, 1], [1, 2, 0]
    ]);
    const selected = await readDatabaseFacts({
      databasePath, conversationId: conversation, taskId: selectedTaskId, allowedRoot
    });
    assert.equal(selected.tasks.length, 1);
    assert.equal(selected.tasks[0].ResultSummary, "private result summary");
    assert.equal(selected.tasks[0].ErrorCode, "codex_turn_failed");
    assert.equal(selected.executions[0].ArtifactManifestJson.includes("result.txt"), true);
    assert.equal(selected.executions[0].DeviceId, executorId);
    assert.equal(selected.executions[0].DeviceStatus, 0);
    assert.equal(selected.executions[0].DeviceLastSeenAtMs, 75);
    assert.equal(selected.inputs[0].QuestionsJson.includes("alpha"), true);
    assert.equal(selected.inputs[0].RequestIdIsString, 1);
    assert.equal(selected.inputs[0].AnswersJson.includes("alpha"), true);
    assert.equal(selected.approvals[0].RequestedActionJson.includes("result.txt"), true);
    assert.deepEqual(Object.keys(selected.approvals[0]).sort(), [
      "ExecutionId", "Id", "Kind", "RequestedActionJson", "Scope", "Status", "TaskId"
    ]);
    assert.equal(selected.notifications[0].ApprovalId, selectedApprovalId);
    assert.deepEqual(Object.keys(selected.notifications[0]).sort(), ["ApprovalId", "Id", "Status", "TaskId", "Type"]);
    assert.equal(selected.events.filter((event) => event.PayloadJson !== undefined).length, 2);
    assert.equal(selected.events.some((event) => event.ClientEventId === "initial-start" && Object.hasOwn(event, "PayloadJson")), false);
    assert.equal(selected.events.some((event) => event.EventType === "task.failed" && Object.hasOwn(event, "PayloadJson")), false);
    assert.deepEqual(selected.events.find((event) => event.EventType === "task.cancellationRequested"),
      { EventType: "task.cancellationRequested", ClientEventId: "cancel" });
    assert.equal(validateContinuationAudit(selected.events, selected.inputs[0], selected.executions[0]), true);
    assert.equal(selected.normalizedMessages.length, 2);
    assert.deepEqual(Object.keys(selected.normalizedMessages[0]).sort(), [
      "Id", "InputModality", "IsTypedSubmission", "OutputModality", "RealtimeSessionId", "Role", "Sequence", "Status"
    ]);
    const response = await readDatabaseFacts({ databasePath, conversationId: conversation, taskId: secondTaskId, allowedRoot });
    assert.deepEqual(response.events, [{ EventType: "task.succeeded", ClientEventId: null }]);
    const serialized = JSON.stringify({ summary, selected, response });
    assert.equal(serialized.includes(markerText), false);
    assert.equal(serialized.includes("client-request-user"), false);
    assert.equal(serialized.includes(markerNotification), false);
    assert.equal(serialized.includes(markerInitialEvent), false);
    assert.equal(serialized.includes("private-task-failed-payload-marker"), false);
    await assert.rejects(readDatabaseFacts({
      databasePath, conversationId: conversation, taskId: "not-a-task-id", allowedRoot
    }), { code: "DATABASE_OBSERVATION_FAILED" });
    const update = new DatabaseSync(databasePath);
    update.prepare("DELETE FROM Tasks WHERE Id=?").run(secondTaskId);
    update.close();
    const legacySingleTask = await readDatabaseFacts({ databasePath, conversationId: conversation });
    assert.equal(legacySingleTask.tasks.length, 1);
    assert.equal(legacySingleTask.tasks[0].ResultSummary, "private result summary");
    assert.equal(legacySingleTask.tasks[0].RealtimeSourceCount, 1);
  } finally {
    try { db.close(); } catch { /* already closed */ }
    await rm(directory, { recursive: true, force: true });
  }
});

test("fixed desktop page reads terminal state from the hidden observer and permits the final public controls", async () => {
  const clicks = [];
  const observerValues = new Map([
    ["phase9b-app-status", "ready"],
    ["phase9b-realtime-status", "connected"],
    ["phase9b-task-count", "0"],
    ["phase9b-realtime-remote-track-count", "2"],
    ["phase9b-terminal-task-count", "2"],
    ["phase9b-terminal-task-id", taskId],
    ["phase9b-terminal-task-status", "succeeded"],
    ["phase9b-approval-count", "1"],
    ["phase9b-approval-status", "pending"],
    ["phase9b-artifact-count", "1"],
    ["phase9b-artifact-restore-status", "complete"]
  ]);
  const makeNode = (id, text, tagName = "SPAN") => ({
    tagName,
    textContent: text,
    disabled: false,
    getAttribute(name) {
      if (name === "data-testid") return id;
      if (name === "aria-busy") return null;
      if (name === "aria-hidden") return null;
      return null;
    },
    click() { clicks.push(id); }
  });
  const observerNodes = [...observerValues].map(([id, text]) => makeNode(id, text));
  const visibleNodes = [
    makeNode("phase9b-terminal-task-count", "2"),
    makeNode("phase9b-terminal-task-id", "different-visible-task-id"),
    makeNode("phase9b-terminal-task-status", "failed"),
    makeNode("phase9b-artifact-sha256", fixtureSha),
    makeNode("phase9b-cancel-task", "Cancel", "BUTTON"),
    makeNode("phase9b-approve", "Approve", "BUTTON"),
    makeNode("phase9b-deny", "Deny", "BUTTON")
  ];
  const observerRoot = {
    querySelectorAll(selector) {
      assert.equal(selector, "[data-testid]");
      return observerNodes;
    }
  };
  let observerRoots = [observerRoot];
  const inputIdentity = { taskId, requestId: "3", requestIdIsString: false };
  class Select {
    options = [{ value: "" }, { value: "alpha" }, { value: "beta" }];
    get value() { return this.selection; }
    set value(value) { this.selection = value; }
    dispatchEvent() {}
  }
  const choice = new Select();
  const pendingForm = { dataset: { taskId, requestId: "3", requestIdIsString: "false" },
    querySelectorAll: selector => selector === "select" ? [choice] : [] };
  let submissions = 0;
  const pendingButton = { closest: () => pendingForm, disabled: false, getAttribute: () => null,
    click() { assert.equal(choice.value, "alpha"); submissions += 1; } };
  let pendingButtons = [pendingButton];
  const terminalCards = [[taskId, "succeeded"], [executionId, "cancelled"]].map(([id, status]) => ({
    querySelector(selector) {
      return { textContent: selector === '[data-testid="phase9b-terminal-task-id"]' ? id : status };
    }
  }));
  const document = {
    querySelectorAll(selector) {
      if (selector === 'button[data-testid="phase9b-answer-input"]') return pendingButtons;
      if (selector === ".sr-only[aria-hidden=\"true\"]") return observerRoots;
      if (selector === '[data-testid="phase9b-terminal-task-list"] [data-testid="phase9b-terminal-task"]') return terminalCards;
      assert.equal(selector, "[data-testid]");
      return [...observerNodes, ...visibleNodes];
    }
  };
  let page;
  try {
    page = await connectDesktopDebugger(45678, {
      fetchImpl: async () => ({
        ok: true,
        async json() {
          return [{
            type: "page",
            url: "file:///private/tmp/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html",
            webSocketDebuggerUrl: "ws://127.0.0.1:45678/devtools/page/owned_final"
          }];
        }
      }),
      WebSocketImpl: class {
        constructor() { this.readyState = 1; this.listeners = new Map(); }
        addEventListener(type, listener) {
          const listeners = this.listeners.get(type) ?? [];
          listeners.push(listener);
          this.listeners.set(type, listeners);
        }
        send(serialized) {
          const command = JSON.parse(serialized);
          let result = {};
          if (command.method === "Runtime.evaluate") {
            const value = runInNewContext(command.params.expression, { document, Event });
            result = { result: { type: typeof value, value } };
          }
          queueMicrotask(() => {
            for (const listener of this.listeners.get("message") ?? []) {
              listener({ data: JSON.stringify({ id: command.id, result }) });
            }
          });
        }
        close() { this.readyState = 3; }
      }
    }, undefined, "file:///private/tmp/Jarvis.app/Contents/Resources/app.asar/dist/renderer/index.html");

    assert.equal(await page.readTestId("phase9b-terminal-task-count"), 2);
    assert.equal(await page.readTestId("phase9b-terminal-task-id"), taskId);
    assert.equal(await page.readTestId("phase9b-terminal-task-status"), "succeeded");
    assert.equal(await page.readTestId("phase9b-realtime-remote-track-count"), 2);
    assert.equal(await page.readTestId("phase9b-approval-count"), 1);
    assert.equal(await page.readTestId("phase9b-approval-status"), "pending");
    assert.equal(await page.readTestId("phase9b-artifact-count"), 1);
    assert.equal(await page.readTestId("phase9b-artifact-sha256"), fixtureSha);
    assert.equal(await page.hasCancelledTask(taskId), false);
    assert.equal(await page.hasCancelledTask(executionId.toUpperCase()), true);
    assert.equal(await page.hasCancelledTask(inputId), false);
    await assert.rejects(page.hasCancelledTask("invalid"), { code: "TASK_ORIGIN_INVALID" });
    assert.equal(await page.hasPendingInput(inputIdentity), true);
    assert.equal(await page.hasPendingInput({ ...inputIdentity, taskId: executionId }), false);
    assert.equal(await page.hasPendingInput({ ...inputIdentity, requestId: "4" }), false);
    assert.equal(await page.hasPendingInput({ ...inputIdentity, requestIdIsString: true }), false);
    assert.equal(await page.answerPendingInput({ ...inputIdentity, requestId: "4" }), false);
    pendingButtons = [pendingButton, pendingButton];
    assert.equal(await page.hasPendingInput(inputIdentity), false);
    pendingButtons = [pendingButton];
    assert.equal(submissions, 0);
    assert.equal(await page.answerPendingInput(inputIdentity), true);
    assert.equal(submissions, 1);
    await page.clickTestId("phase9b-cancel-task");
    await page.clickTestId("phase9b-approve");
    await page.clickTestId("phase9b-deny");
    assert.deepEqual(clicks, ["phase9b-cancel-task", "phase9b-approve", "phase9b-deny"]);

    observerRoots = [observerRoot, observerRoot];
    assert.equal(await page.readTestId("phase9b-terminal-task-id"), "");
    assert.equal(typeof validatePending, "function");
    assert.equal(typeof validateCompleted, "function");
  } finally {
    page?.close();
  }
});
