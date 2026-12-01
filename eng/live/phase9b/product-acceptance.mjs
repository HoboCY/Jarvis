import { createHash, createHmac } from "node:crypto";
import { execFile as childExecFile, spawn as childSpawn } from "node:child_process";
import { lstat, readFile } from "node:fs/promises";
import { basename, isAbsolute, join, relative, resolve, sep } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { ProcessSupervisor } from "./process-supervisor.mjs";
import { createInteractiveSession } from "./interactive.mjs";
import { allocateLoopbackPort } from "./isolation.mjs";
import {
  createDesktopAutomationDriver,
  DESKTOP_AUTOMATION_ACTION_IDS,
  DESKTOP_AUTOMATION_TEST_IDS,
  sanitizeDesktopAutomationOutput
} from "./desktop-automation.mjs";

const SCENARIO = "product-acceptance-i";
const GAPS_SCENARIO = "product-acceptance-gaps";
const SECURITY_STATUS = "RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE";
const FIXTURE_NAME = "phase9b-nonce-fixture.json";
const ROTATION_AFTER_MS = 40_000;
const MAX_REALTIME_CONNECTIONS = 4;
const CONTINUITY_MESSAGE = "Phase 9B restored conversation continuity check. Reply briefly without delegating any task.";
export const PRIMER_MESSAGE = "A local device task will ask me to choose alpha or beta before it reads its assigned fixture. Keep this read-only context for my next request. For this message only, acknowledge it briefly in text.";
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
const SAFE_ERRORS = new Set([
  "BLOCKED_CODEX_AUTH", "BLOCKED_PROVIDER_ACCESS", "BLOCKED_PROVIDER_CONFIG",
  "BLOCKED_SECURITY_REMEDIATION", "BLOCKED_TOOLCHAIN", "BUDGET_EXHAUSTED",
  "CLEANUP_FAILED", "DATABASE_OBSERVATION_FAILED", "DESKTOP_DEBUGGER_UNAVAILABLE",
  "FIXTURE_INVALID", "INTERRUPTED", "INVALID_LIVE_CONFIGURATION",
  "OFFLINE_GATES_REQUIRED", "PREEXISTING_TASK", "PROCESS_ERROR",
  "REALTIME_UNAVAILABLE", "SCENARIO_FAILED", "TASK_ORIGIN_INVALID",
  "TIMEOUT", "UI_OPERATION_UNAVAILABLE", "UNEXPECTED_DUPLICATE", "USER_INPUT_INVALID"
]);
const FAILURE_STAGES = new Set([
  "prepare", "start-services", "desktop-attach", "initial-state", "realtime-connect",
  "conversation-ready", "task-input", "node-restart", "answer-submit", "task-completion",
  "signalr-catch-up", "rotation", "normal-quit", "cold-start", "cleanup"
]);
const TASK_INPUT_FAILURE_CHECKS = new Set([
  "primer-task-present", "primer-facts-invalid", "primer-id-invalid", "pending-origin-invalid",
  "pending-state-invalid", "pending-envelope-invalid", "pending-question-invalid", "primer-source-mismatch"
]);
const FIXTURE_FAILURE_CHECKS = new Set([
  "fixture-read-invalid", "fixture-shape-invalid", "fixture-hash-changed", "result-invalid",
  "result-missing-nonce", "result-missing-alpha", "attachment-read-unconfirmed"
]);
const REALTIME_STATES = new Set(["disconnected", "connecting", "connected", "error"]);
const DELEGATE_IPC_ERROR_CATEGORIES = new Set([
  "unavailable", "none", "invalid_input", "not_found", "not_pending", "forbidden", "unauthorized",
  "conflict", "expired", "cancelled", "already_completed", "unsupported", "not_configured",
  "network_unavailable", "timeout", "backend_unavailable", "persistence_unavailable", "wake_unavailable", "unknown"
]);
const TASK_ERROR_CODES = new Set([
  "CODEX_PENDING_INTERACTION_NOT_RESUMABLE", "codex_turn_outcome_uncertain", "phase9b_budget_admission_failed",
  "codex_recovery_exhausted", "codex_user_input_invalid", "codex_user_input_not_pending",
  "codex_user_input_unresolved", "codex_completion_incomplete", "codex_turn_failed",
  "codex_turn_status_invalid", "codex_turn_interrupted", "codex_turn_cancelled"
]);
const ID = Object.freeze({
  app: DESKTOP_AUTOMATION_TEST_IDS.appStatus,
  realtime: DESKTOP_AUTOMATION_TEST_IDS.realtimeStatus,
  remoteTrackCount: DESKTOP_AUTOMATION_TEST_IDS.remoteTrackCount,
  conversation: DESKTOP_AUTOMATION_TEST_IDS.conversationId,
  messages: DESKTOP_AUTOMATION_TEST_IDS.messageCount,
  tasks: DESKTOP_AUTOMATION_TEST_IDS.taskCount,
  device: DESKTOP_AUTOMATION_TEST_IDS.deviceStatus,
  codexTask: DESKTOP_AUTOMATION_TEST_IDS.codexTaskStatus,
  userInput: DESKTOP_AUTOMATION_TEST_IDS.userInputStatus,
  delegateToolAdvertised: DESKTOP_AUTOMATION_TEST_IDS.delegateToolAdvertised,
  delegateTextResponseCount: DESKTOP_AUTOMATION_TEST_IDS.delegateTextResponseCount,
  delegateToolResponseCount: DESKTOP_AUTOMATION_TEST_IDS.delegateToolResponseCount,
  delegateSdkCallCount: DESKTOP_AUTOMATION_TEST_IDS.delegateSdkCallCount,
  delegateIpcStartCount: DESKTOP_AUTOMATION_TEST_IDS.delegateIpcStartCount,
  delegateIpcSuccessCount: DESKTOP_AUTOMATION_TEST_IDS.delegateIpcSuccessCount,
  delegateIpcErrorCount: DESKTOP_AUTOMATION_TEST_IDS.delegateIpcErrorCount,
  delegateIpcLastErrorCategory: DESKTOP_AUTOMATION_TEST_IDS.delegateIpcLastErrorCategory,
  signalr: DESKTOP_AUTOMATION_TEST_IDS.signalrStatus,
  terminalTaskCount: DESKTOP_AUTOMATION_TEST_IDS.terminalTaskCount,
  terminalTaskId: DESKTOP_AUTOMATION_TEST_IDS.terminalTaskId,
  terminalTaskStatus: DESKTOP_AUTOMATION_TEST_IDS.terminalTaskStatus,
  artifactCount: DESKTOP_AUTOMATION_TEST_IDS.artifactCount,
  artifactRestoreStatus: DESKTOP_AUTOMATION_TEST_IDS.artifactRestoreStatus,
  notificationCount: DESKTOP_AUTOMATION_TEST_IDS.notificationCount,
  completedNotificationCount: DESKTOP_AUTOMATION_TEST_IDS.completedNotificationCount,
  approvalCount: DESKTOP_AUTOMATION_TEST_IDS.approvalCount,
  approvalStatus: DESKTOP_AUTOMATION_TEST_IDS.approvalStatus,
  artifactSha256: DESKTOP_AUTOMATION_TEST_IDS.artifactSha256
});
const ACTION = Object.freeze({
  connect: DESKTOP_AUTOMATION_ACTION_IDS.connectRealtime,
  send: DESKTOP_AUTOMATION_ACTION_IDS.sendFixture,
  answer: DESKTOP_AUTOMATION_ACTION_IDS.answerInput,
  cancelTask: DESKTOP_AUTOMATION_ACTION_IDS.cancelTask,
  approve: DESKTOP_AUTOMATION_ACTION_IDS.approve,
  deny: DESKTOP_AUTOMATION_ACTION_IDS.deny
});
const PENDING_TASK = 4;
const PENDING_EXECUTION = 7;
const SUCCEEDED_TASK = 7;
const SUCCEEDED_EXECUTION = 4;
const PENDING_INPUT = 0;
const ANSWERED_INPUT = 1;

function fail(code, failureCheck) {
  const error = new Error("Targeted acceptance stopped.");
  error.code = SAFE_ERRORS.has(code) ? code : "SCENARIO_FAILED";
  if (TASK_INPUT_FAILURE_CHECKS.has(failureCheck)) error.taskInputFailureCheck = failureCheck;
  if (FIXTURE_FAILURE_CHECKS.has(failureCheck)) error.fixtureFailureCheck = failureCheck;
  return error;
}
function plain(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value)
    && Object.getPrototypeOf(value) === Object.prototype;
}
function field(value, name) {
  if (!plain(value)) return undefined;
  const camel = name[0].toLowerCase() + name.slice(1);
  return Object.hasOwn(value, name) ? value[name] : value[camel];
}
function errorCode(error) {
  return SAFE_ERRORS.has(error?.code) ? error.code : "SCENARIO_FAILED";
}
function emptyResult(status, code, gapsMode = false) {
  const booleans = {
    sameConversation: false, sameTask: false, sameExecution: false, sameThread: false,
    sideEffectFree: false, cleaned: false, duplicateFree: false, terminal: false,
    continuationUsed: false, answerConsumed: false, fixtureUnchanged: false,
    normalQuitCompleted: false
  };
  if (gapsMode) Object.assign(booleans, gapBooleans());
  const automation = sanitizeDesktopAutomationOutput({
    status,
    counts: createOutputCounts(gapsMode),
    booleans: { ...booleans, cleaned: false }
  });
  return {
    schemaVersion: 1, scenario: gapsMode ? GAPS_SCENARIO : SCENARIO, status, evidenceStatus: "LIVE_PARTIAL",
    errorCategory: code, deviceNodeRestarts: 0, cleaned: false,
    normalQuitCompleted: false, automation
  };
}
function gapBooleans() {
  return {
    signalrPaused: false,
    automaticRefresh: false,
    conversationRestored: false,
    noExtraConversation: false,
    noOrphanConnectedSession: false,
    messageSequenceContinues: false,
    oldSessionRotated: false,
    newSessionConnected: false,
    shutdownAcknowledged: false
  };
}
function createOutputCounts(gapsMode = false) {
  const counts = { codexTasks: 0, retries: 0, executionCount: 0, taskCount: 0, eventCount: 0, messageCount: 0 };
  if (gapsMode) Object.assign(counts, { conversationCount: 0, notificationCount: 0, realtimeConnectionCount: 0 });
  return counts;
}
function liveGate(argv, env, flag) {
  return Array.isArray(argv) && argv.length === 1 && argv[0] === flag
    && env !== null && typeof env === "object" && !Array.isArray(env)
    && Object.hasOwn(env, "PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED")
    && env.PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED === "1";
}
function sessionOptions(env, gapsMode = false) {
  if (env.PHASE9B_FINAL_AUTH_METADATA !== undefined
      || env.PHASE9B_FINAL_CANDIDATE_SHA !== undefined
      || env.PHASE9B_CODEX_HOME !== undefined
      || env.PHASE9B_ISOLATED_CODEX_HOME !== undefined) throw fail("INVALID_LIVE_CONFIGURATION");
  const paths = {
    codexPath: env.PHASE9B_CODEX_PATH,
    userSecretsPath: env.PHASE9B_PROVIDER_CONFIG_FILE,
    targetedAuthMetadataPath: env.PHASE9B_TARGETED_AUTH_METADATA,
    apiBinaryPath: env.PHASE9B_API_PATH,
    deviceNodePath: env.PHASE9B_DEVICE_NODE_PATH,
    desktopAppPath: env.PHASE9B_DESKTOP_APP_PATH
  };
  for (const path of Object.values(paths)) {
    if (typeof path !== "string" || !isAbsolute(path) || path.length === 0
        || /[\0\r\n]/.test(path)) throw fail("INVALID_LIVE_CONFIGURATION");
  }
  if (env.PHASE9B_SECURITY_REMEDIATION_STATUS !== SECURITY_STATUS) {
    throw fail("BLOCKED_SECURITY_REMEDIATION");
  }
  const preflightCalls = env.PHASE9B_PROVIDER_PREFLIGHT_CALLS === undefined
    ? 0 : Number(env.PHASE9B_PROVIDER_PREFLIGHT_CALLS);
  if (!Number.isSafeInteger(preflightCalls) || preflightCalls < 0 || preflightCalls > 12) {
    throw fail("INVALID_LIVE_CONFIGURATION");
  }
  return {
    repositoryRoot: process.cwd(), ...paths,
    preflightProviderCalls: preflightCalls,
    securityRemediationStatus: SECURITY_STATUS,
    useLaunchd: env.PHASE9B_USE_LAUNCHD === "1",
    ...(gapsMode ? {
      desktopExecutablePath: join(paths.desktopAppPath, "Contents", "MacOS", "Jarvis"),
      rotationAfterMs: ROTATION_AFTER_MS
    } : {}),
    budgetOptions: { codexTasks: 1, retries: 1 }
  };
}
function sessionFailure(status) {
  if (status === "BLOCKED_SECURITY_REMEDIATION") return "BLOCKED_SECURITY_REMEDIATION";
  if (status === "BLOCKED_PROVIDER_CONFIG") return "BLOCKED_PROVIDER_CONFIG";
  if (status === "BLOCKED_PROVIDER_ACCESS") return "BLOCKED_PROVIDER_ACCESS";
  if (status === "BLOCKED_CODEX_AUTH") return "BLOCKED_CODEX_AUTH";
  if (status === "BLOCKED_TOOLCHAIN") return "BLOCKED_TOOLCHAIN";
  if (status === "LIVE_BUDGET_EXHAUSTED") return "BUDGET_EXHAUSTED";
  return "SCENARIO_FAILED";
}
function checkAbort(signal) {
  if (signal?.aborted) throw fail("INTERRUPTED");
}
export function taskAttachmentReference(path, sha256) {
  if (!isAbsolute(path) || !/^[a-f0-9]{64}$/.test(sha256)) throw fail("FIXTURE_INVALID");
  const reference = pathToFileURL(path);
  reference.hash = "sha256=" + sha256;
  return reference.href;
}
export function taskInputPrompt(path, allowedRoot, primerMessageId, sha256, mode = "resume") {
  if (!["resume", "cancel"].includes(mode) || !UUID.test(primerMessageId)) throw fail("INVALID_LIVE_CONFIGURATION");
  const question = "Before any other action, use the native request_user_input tool to ask exactly one question with id choice, "
    + "isSecret false, and exactly the options alpha followed by beta. Use those exact labels without a Recommended suffix. "
    + "Omit autoResolutionMs because an explicit answer is required. Wait for my explicit answer.";
  const goal = mode === "cancel" ? question + " No further action is required before cancellation."
    : question + " After the answer, read only the fixture file at " + JSON.stringify(path) + " using read_task_attachment with attachmentIndex 0 and return the fixture nonce and selected answer only. Do not read any other file, write files, run commands, "
    + "access the network, request approval, or take any other action.";
  const argumentsJson = JSON.stringify({
    goal,
    expectedOutput: null,
    requiredCapabilities: ["localFiles"],
    preferredDeviceId: null,
    sourceMessageIds: [primerMessageId],
    attachmentRefs: mode === "resume" ? [taskAttachmentReference(path, sha256)] : [],
    capabilityEnvelope: {
      readFiles: true,
      writeFiles: false,
      runCommands: false,
      network: false,
      allowedRoots: [allowedRoot]
    }
  });
  return [
    "/task From this Realtime conversation, call delegate_task exactly once. Queue the task now.",
    "The device worker will ask for my answer after the task starts.",
    "delegate_task arguments: " + argumentsJson
  ].join(" ");
}

export async function runTargetedI(options = {}) {
  return await runTargetedController(options, false);
}

export async function runTargetedGaps(options = {}) {
  return await runTargetedController(options, true);
}

async function runTargetedController({ argv = process.argv.slice(2), env = process.env, signal, dependencies = {} } = {}, gapsMode) {
  const flag = gapsMode ? "--run-targeted-gaps" : "--run-targeted-i";
  if (!liveGate(argv, env, flag)) return emptyResult("BLOCKED", "OFFLINE_GATES_REQUIRED", gapsMode);
  let options;
  try {
    options = sessionOptions(env, gapsMode);
  } catch (error) {
    return emptyResult("BLOCKED", errorCode(error), gapsMode);
  }

  const desktopCapture = gapsMode
    ? createDesktopProcessCapture(options.desktopExecutablePath, dependencies.spawnProcess ?? childSpawn)
    : null;
  if (gapsMode) options.processSupervisor = new ProcessSupervisor({ spawnProcess: desktopCapture.spawnProcess });

  const createSession = dependencies.createSession ?? createInteractiveSession;
  const allocatePort = dependencies.allocateLoopbackPort ?? allocateLoopbackPort;
  const connect = dependencies.connectDesktop ?? connectDesktopDebugger;
  const readFacts = dependencies.readFacts ?? readDatabaseFacts;
  const hashFixture = dependencies.readFixtureHash ?? fixtureHash;
  const loadFixture = dependencies.readFixture ?? fixtureValue;
  const sleep = dependencies.sleep ?? delay;
  const getOwnedDesktop = dependencies.getOwnedDesktop ?? desktopCapture?.getCurrent;

  let session;
  let page;
  let status = "FAIL";
  let code = "SCENARIO_FAILED";
  let failureStage = "prepare";
  let realtimeState;
  let taskInputObservation;
  let taskInputFailureCheck;
  let taskCompletionObservation;
  let fixtureFailureCheck;
  const setFailureStage = (stage) => {
    if (!FAILURE_STAGES.has(stage)) throw fail("SCENARIO_FAILED");
    failureStage = stage;
  };
  const observeRealtimeState = (value) => {
    realtimeState = REALTIME_STATES.has(value) ? value : undefined;
  };
  let cleaned = false;
  let restarts = 0;
  let outputCounts = createOutputCounts(gapsMode);
  let outputBooleans = {
    sameConversation: false, sameTask: false, sameExecution: false, sameThread: false,
    sideEffectFree: false, duplicateFree: false, terminal: false, continuationUsed: false,
    answerConsumed: false, fixtureUnchanged: false, normalQuitCompleted: false
  };
  if (gapsMode) Object.assign(outputBooleans, gapBooleans());
  let outputIds = {};
  let outputHashes = {};

  try {
    checkAbort(signal);
    session = createSession(options);
    const portInfo = await allocatePort();
    if (!plain(portInfo) || portInfo.host !== "127.0.0.1"
        || !Number.isSafeInteger(portInfo.port) || portInfo.port < 1 || portInfo.port > 65535) {
      throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    }
    const prepared = await session.prepare();
    if (prepared?.status !== "PREPARED") throw fail(sessionFailure(prepared?.status));

    const isolation = session.isolation;
    const fixturePath = session.privatePaths?.nonceFixturePath;
    const allowedRoot = isolation?.directories?.allowedRoot;
    const databaseDirectory = isolation?.directories?.database;
    const desktopProfile = isolation?.directories?.desktopProfile;
    const databasePath = typeof databaseDirectory === "string" ? join(databaseDirectory, "jarvis.db") : "";
    if (![fixturePath, allowedRoot, databasePath, desktopProfile].every((value) =>
      typeof value === "string" && isAbsolute(value))) throw fail("SCENARIO_FAILED");
    assertFixturePath(fixturePath, allowedRoot);
    const beforeHash = await hashFixture(fixturePath, allowedRoot);

    options.desktopArguments = [
      "--phase9b-live", "--force-renderer-accessibility",
      ...(gapsMode ? ["--phase9b-observe-realtime"] : []),
      "--user-data-dir=" + desktopProfile,
      "--remote-debugging-address=127.0.0.1",
      "--remote-debugging-port=" + String(portInfo.port)
    ];
    setFailureStage("start-services");
    const started = await session.start();
    if (started?.status !== "STARTED") throw fail(sessionFailure(started?.status));
    checkAbort(signal);

    setFailureStage("desktop-attach");
    if (gapsMode) assertOwnedDesktop(getOwnedDesktop?.(), options.desktopExecutablePath);
    const expectedRendererUrl = pathToFileURL(join(options.desktopAppPath, "Contents", "Resources",
      "app.asar", "dist", "renderer", "index.html")).href;
    page = await connect(portInfo.port, dependencies, signal, expectedRendererUrl);
    if (!page || typeof page.readTestId !== "function" || typeof page.clickTestId !== "function"
        || typeof page.fillFixtureInput !== "function" || typeof page.selectAlpha !== "function"
        || typeof page.close !== "function"
        || gapsMode && (typeof page.pauseSignalR !== "function" || typeof page.resumeSignalR !== "function"
          || typeof page.getSignalRState !== "function")) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    const driver = createDesktopAutomationDriver({ page });

    setFailureStage("initial-state");
    const first = await readUi(driver, [ID.app, ID.realtime, ID.tasks], observeRealtimeState);
    if (first[ID.tasks] !== 0) throw fail("PREEXISTING_TASK");
    if (!REALTIME_STATES.has(realtimeState) || realtimeState === "error") {
      setFailureStage("realtime-connect");
      throw fail("REALTIME_UNAVAILABLE");
    }
    const initialObservation = await session.observe();
    updateBudgets(initialObservation, outputCounts, gapsMode);
    const noTaskFacts = await readFacts({ databasePath, conversationId: null, allowedRoot });
    if (!factSnapshot(noTaskFacts) || noTaskFacts.tasks.length !== 0
        || gapsMode && (!Number.isSafeInteger(noTaskFacts.conversationCount)
          || noTaskFacts.conversationCount < 0 || noTaskFacts.conversationCount > 1
          || !Number.isSafeInteger(noTaskFacts.messageProgress?.count)
          || noTaskFacts.messageProgress.count !== 0)) {
      throw fail("PREEXISTING_TASK");
    }

    setFailureStage("realtime-connect");
    if (!REALTIME_STATES.has(realtimeState) || realtimeState === "error") throw fail("REALTIME_UNAVAILABLE");
    if (realtimeState === "disconnected") await clickUi(driver, ACTION.connect);
    if (realtimeState !== "connected") {
      await poll(async () => {
        const ui = await readUi(driver, [ID.realtime], observeRealtimeState);
        if (!REALTIME_STATES.has(realtimeState) || realtimeState === "error") throw fail("REALTIME_UNAVAILABLE");
        return realtimeState === "connected" ? ui : null;
      }, Boolean, 120_000, sleep, signal);
    }
    setFailureStage("conversation-ready");
    const conversation = await readUi(driver, [ID.conversation, ID.tasks]);
    const conversationId = conversation[ID.conversation];
    if (!UUID.test(conversationId) || conversation[ID.tasks] !== 0) throw fail("REALTIME_UNAVAILABLE");
    const baseObservation = await session.observe(conversationId);
    updateBudgets(baseObservation, outputCounts, gapsMode);
    if (baseObservation.services?.api !== "started" || baseObservation.services?.desktop !== "started") {
      throw fail("REALTIME_UNAVAILABLE");
    }
    const conversationStartFacts = await poll(async () => {
      const facts = await readFacts({ databasePath, conversationId, allowedRoot });
      return Array.isArray(facts?.sessions) && facts.sessions.length === 1
        && facts.sessions[0].Status === 1 && facts.sessions[0].EndedAtMs === null
        ? facts : null;
    }, Boolean, 30_000, sleep, signal);
    if (!validateRealtimeSessions(conversationStartFacts.sessions, conversationId, "connected")) {
      throw fail("REALTIME_UNAVAILABLE");
    }
    if (gapsMode) {
      if (conversationStartFacts.conversationCount !== 1
          || !Number.isSafeInteger(conversationStartFacts.messageProgress?.count)
          || conversationStartFacts.messageProgress.count !== 0) throw fail("PREEXISTING_TASK");
      outputCounts.conversationCount = conversationStartFacts.conversationCount;
      outputCounts.realtimeConnectionCount = conversationStartFacts.sessions.length;
    }
    if (!Array.isArray(conversationStartFacts.tasks) || conversationStartFacts.tasks.length !== 0
        || !Array.isArray(conversationStartFacts.executions) || conversationStartFacts.executions.length !== 0
        || !Array.isArray(conversationStartFacts.inputs) || conversationStartFacts.inputs.length !== 0
        || !Array.isArray(conversationStartFacts.approvals) || conversationStartFacts.approvals.length !== 0) {
      throw fail("PREEXISTING_TASK");
    }
    const initialSessionId = conversationStartFacts.sessions[0].Id;
    const baselineSequence = conversationStartFacts.messageProgress?.maxSequence;
    if (!Number.isSafeInteger(baselineSequence) || baselineSequence < 0) throw fail("DATABASE_OBSERVATION_FAILED");

    setFailureStage("task-input");
    if (await page.fillFixtureInput(PRIMER_MESSAGE) !== true) throw fail("UI_OPERATION_UNAVAILABLE");
    await clickUi(driver, ACTION.send);

    const primer = await poll(async () => {
      checkAbort(signal);
      const [ui, facts, observation] = await Promise.all([
        readUi(driver, [ID.realtime, ID.tasks], observeRealtimeState),
        readFacts({ databasePath, conversationId, allowedRoot }),
        session.observe(conversationId)
      ]);
      updateBudgets(observation, outputCounts, gapsMode);
      if (ui[ID.realtime] !== "connected") throw fail("REALTIME_UNAVAILABLE");
      if (ui[ID.tasks] !== 0 || observation.facts.codexTasks !== 0 || observation.budgets.used.codexTasks !== 0) {
        const counts = [ui[ID.tasks], observation.facts.codexTasks, observation.budgets.used.codexTasks];
        throw fail("TASK_ORIGIN_INVALID", counts.some((count) => Number.isSafeInteger(count) && count > 0)
          ? "primer-task-present" : "primer-facts-invalid");
      }
      if (!validateRealtimeSessions(facts?.sessions, conversationId, "connected")
          || !sameGuid(facts.sessions[0].Id, initialSessionId)) throw fail("REALTIME_UNAVAILABLE");
      if (!Array.isArray(facts.tasks) || !Array.isArray(facts.executions)
          || !Array.isArray(facts.inputs) || !Array.isArray(facts.approvals)) {
        throw fail("TASK_ORIGIN_INVALID", "primer-facts-invalid");
      }
      if (facts.tasks.length !== 0 || facts.executions.length !== 0
          || facts.inputs.length !== 0 || facts.approvals.length !== 0) {
        throw fail("TASK_ORIGIN_INVALID", "primer-task-present");
      }
      const message = selectPrimerMessage(facts.normalizedMessages, baselineSequence, initialSessionId);
      if (message === null) return null;
      const assistantCompleted = facts.normalizedMessages.some((item) => plain(item)
        && item.Role === 1 && item.Status === 2 && sameGuid(item.RealtimeSessionId, initialSessionId)
        && Number.isSafeInteger(item.Sequence) && item.Sequence > message.Sequence);
      return assistantCompleted ? { message } : null;
    }, Boolean, 120_000, sleep, signal);
    const primerMessageId = primer.message.Id;
    if (!UUID.test(primerMessageId)) throw fail("TASK_ORIGIN_INVALID", "primer-id-invalid");

    if (await page.fillFixtureInput(taskInputPrompt(fixturePath, allowedRoot, primerMessageId, beforeHash)) !== true) {
      throw fail("UI_OPERATION_UNAVAILABLE");
    }
    await clickUi(driver, ACTION.send);

    const pending = await poll(async () => {
      checkAbort(signal);
      const [ui, facts, observation] = await Promise.all([
        readUi(driver, [ID.tasks, ID.userInput, ID.delegateToolAdvertised, ID.delegateTextResponseCount,
          ID.delegateToolResponseCount, ID.delegateSdkCallCount, ID.delegateIpcStartCount, ID.delegateIpcSuccessCount,
          ID.delegateIpcErrorCount, ID.delegateIpcLastErrorCategory]),
        readFacts({ databasePath, conversationId, allowedRoot }),
        session.observe(conversationId)
      ]);
      taskInputObservation = observeTaskInput(ui, facts);
      updateBudgets(observation, outputCounts, gapsMode);
      const persistedFailure = persistedTaskFailure(facts?.tasks);
      if (persistedFailure !== null) throw fail(persistedFailure);
      if (facts?.tasks?.length > 1 || facts?.executions?.length > 1 || facts?.inputs?.length > 1) {
        throw fail("UNEXPECTED_DUPLICATE");
      }
      return facts?.tasks?.length === 1 && ui[ID.userInput] === "pending"
        ? { ui, facts, observation } : null;
    }, Boolean, 120_000, sleep, signal);
    validatePending(pending.facts, conversationId, allowedRoot);
    if (!sameGuid(pending.facts.tasks[0].CreatedByMessageId, primerMessageId)) {
      throw fail("TASK_ORIGIN_INVALID", "primer-source-mismatch");
    }
    if (pending.ui[ID.tasks] !== 1) throw fail("UNEXPECTED_DUPLICATE");
    const identity = identityOf(pending.facts);
    outputCounts.codexTasks = 1;
    outputCounts.taskCount = 1;
    outputCounts.executionCount = 1;
    outputCounts.eventCount = pending.facts.events.length;

    setFailureStage("node-restart");
    const restarted = await session.restart("deviceNode");
    restarts += 1;
    if (restarts !== 1 || restarted?.status !== "RESTARTED" || restarted?.service !== "deviceNode") {
      throw fail("PROCESS_ERROR");
    }
    const recovered = await poll(async () => {
      checkAbort(signal);
      const [ui, facts, observation] = await Promise.all([
        readUi(driver, [ID.tasks, ID.userInput]),
        readFacts({ databasePath, conversationId, allowedRoot }),
        session.observe(conversationId)
      ]);
      updateBudgets(observation, outputCounts, gapsMode);
      const persistedFailure = persistedTaskFailure(facts?.tasks);
      if (persistedFailure !== null) throw fail(persistedFailure);
      if (facts?.tasks?.length > 1 || facts?.executions?.length > 1 || facts?.inputs?.length > 1) {
        throw fail("UNEXPECTED_DUPLICATE");
      }
      return facts?.inputs?.length === 1 && facts.inputs[0].Status === PENDING_INPUT
        && ui[ID.userInput] === "pending"
        && observation?.services?.deviceNode === "started"
        && observation?.device?.registered === true
        && observation?.device?.online === 1 ? { ui, facts, observation } : null;
    }, Boolean, 120_000, sleep, signal);
    validatePending(recovered.facts, conversationId, allowedRoot);
    if (!sameIdentity(identity, identityOf(recovered.facts))
        || recovered.ui[ID.tasks] !== 1
        || recovered.observation.services?.deviceNode !== "started"
        || recovered.observation.device?.registered !== true
        || recovered.observation.device?.online !== 1) throw fail("TASK_ORIGIN_INVALID");

    if (gapsMode) {
      if (await page.pauseSignalR() !== "paused" || await page.getSignalRState() !== "paused") {
        throw fail("UI_OPERATION_UNAVAILABLE");
      }
      await poll(async () => await readUi(driver, [ID.signalr, ID.completedNotificationCount]),
        (ui) => ui[ID.signalr] === "disconnected" && ui[ID.completedNotificationCount] === 0, 15_000, sleep, signal);
      outputBooleans.signalrPaused = true;
    }

    setFailureStage("answer-submit");
    if (await page.selectAlpha() !== true) throw fail("UI_OPERATION_UNAVAILABLE");
    await clickUi(driver, ACTION.answer);
    setFailureStage("task-completion");
    const completed = await poll(async () => {
      checkAbort(signal);
      const [ui, facts, observation] = await Promise.all([
        gapsMode ? readUi(driver, [ID.signalr]) : readTerminalUi(driver, [ID.tasks, ID.messages, ID.userInput,
          ID.terminalTaskCount, ID.terminalTaskId, ID.terminalTaskStatus]),
        readFacts({ databasePath, conversationId, allowedRoot }),
        session.observe(conversationId)
      ]);
      taskCompletionObservation = observeTaskCompletion(facts);
      updateBudgets(observation, outputCounts, gapsMode);
      const persistedFailure = persistedTaskFailure(facts?.tasks);
      if (persistedFailure !== null) throw fail(persistedFailure);
      if (facts?.tasks?.length > 1 || facts?.executions?.length > 1 || facts?.inputs?.length > 1) {
        throw fail("UNEXPECTED_DUPLICATE");
      }
      return facts?.tasks?.length === 1 && facts.tasks[0].Status === SUCCEEDED_TASK
        && facts?.executions?.length === 1 && facts.executions[0].Status === SUCCEEDED_EXECUTION
        && facts?.inputs?.length === 1 && facts.inputs[0].Status === ANSWERED_INPUT
        && (gapsMode
          ? ui[ID.signalr] === "disconnected" && await page.getSignalRState() === "paused"
          : ui[ID.userInput] === "ready" && showsOnlyCompletedTask(ui, identity.taskId))
        ? { ui, facts, observation } : null;
    }, Boolean, 300_000, sleep, signal);

    taskCompletionObservation = observeTaskCompletion(completed.facts);
    if (completed.facts.events.filter((event) => event.EventType === "task.completed").length !== 1) {
      throw fail("UNEXPECTED_DUPLICATE");
    }
    validateCompleted(completed.facts, identity, conversationId, allowedRoot);
    let fixture;
    try {
      fixture = await loadFixture(fixturePath, allowedRoot);
    } catch (error) {
      if (error?.code === "FIXTURE_INVALID") throw fail("FIXTURE_INVALID", "fixture-read-invalid");
      throw error;
    }
    const task = completed.facts.tasks[0];
    const execution = completed.facts.executions[0];
    const input = completed.facts.inputs[0];
    if (!plain(fixture) || !UUID.test(fixture.nonce ?? "")) {
      throw fail("FIXTURE_INVALID", "fixture-shape-invalid");
    }
    if (fixture.sha256 !== beforeHash) throw fail("FIXTURE_INVALID", "fixture-hash-changed");
    if (typeof task.ResultSummary !== "string") throw fail("FIXTURE_INVALID", "result-invalid");
    if (!task.ResultSummary.includes(fixture.nonce)) throw fail("FIXTURE_INVALID", "result-missing-nonce");
    if (!task.ResultSummary.toLowerCase().includes("alpha")) throw fail("FIXTURE_INVALID", "result-missing-alpha");

    if (!hasConfirmedAttachmentRead(completed.facts.events, execution.CodexTurnId)) {
      throw fail("FIXTURE_INVALID", "attachment-read-unconfirmed");
    }

    const salt = isolation.safetyIdentifierSalt;
    outputIds = {
      codexThreadIdHash: hashId(salt, execution.CodexThreadId),
      codexTurnIdHash: hashId(salt, execution.CodexTurnId),
      requestIdHash: hashId(salt, input.RequestId)
    };
    outputHashes = { artifactSha256: fixture.sha256 };
    outputCounts.codexTasks = 1;
    outputCounts.executionCount = 1;
    outputCounts.taskCount = 1;
    outputCounts.eventCount = completed.facts.events.length;
    outputCounts.messageCount = gapsMode ? completed.facts.messageProgress?.count ?? 0 : completed.ui[ID.messages];
    outputBooleans = {
      ...outputBooleans,
      sameConversation: true,
      sameTask: task.Id === identity.taskId,
      sameExecution: execution.Id === identity.executionId,
      sameThread: execution.CodexThreadId === identity.threadId,
      sideEffectFree: readOnlyEnvelope(task.CapabilityEnvelopeJson, allowedRoot),
      duplicateFree: completed.facts.events.filter((event) => event.EventType === "task.completed").length === 1,
      terminal: true,
      continuationUsed: true,
      answerConsumed: input.Status === ANSWERED_INPUT
        && (gapsMode || completed.ui[ID.userInput] === "ready"),
      fixtureUnchanged: fixture.sha256 === beforeHash,
      ...(gapsMode ? {} : { normalQuitCompleted: false })
    };
    if (!outputBooleans.sameTask || !outputBooleans.sameExecution || !outputBooleans.sameThread
        || !outputBooleans.sideEffectFree || !outputBooleans.duplicateFree || !outputBooleans.answerConsumed
        || !outputBooleans.fixtureUnchanged || execution.CodexTurnId === identity.turnId) {
      throw fail("SCENARIO_FAILED");
    }
    if (gapsMode) {
      await proveTargetedGaps({
        session, page, setPage: (value) => { page = value; }, setFailureStage, observeRealtimeState,
        port: portInfo.port,
        connect, dependencies, readFacts, sleep, signal, getOwnedDesktop, expectedRendererUrl,
        expectedExecutable: options.desktopExecutablePath,
        terminateDesktop: dependencies.terminateDesktop ?? terminateOwnedDesktopNormally,
        completedFacts: completed.facts, conversationId, identity, allowedRoot, databasePath,
        salt, outputCounts, outputBooleans,
        outputIds, outputHashes, initialSessionId: conversationStartFacts.sessions[0].Id
      });
      if (!outputBooleans.signalrPaused || !outputBooleans.oldSessionRotated
          || !outputBooleans.newSessionConnected || !outputBooleans.shutdownAcknowledged
          || !outputBooleans.normalQuitCompleted || !outputBooleans.automaticRefresh
          || !outputBooleans.conversationRestored || !outputBooleans.noExtraConversation
          || !outputBooleans.noOrphanConnectedSession || !outputBooleans.messageSequenceContinues) {
        throw fail("SCENARIO_FAILED");
      }
    }
    status = "PASS";
    code = null;
  } catch (error) {
    status = error?.code === "OFFLINE_GATES_REQUIRED" ? "BLOCKED" : "FAIL";
    code = errorCode(error);
    if (TASK_INPUT_FAILURE_CHECKS.has(error?.taskInputFailureCheck)) {
      taskInputFailureCheck = error.taskInputFailureCheck;
    }
    if (FIXTURE_FAILURE_CHECKS.has(error?.fixtureFailureCheck)) {
      fixtureFailureCheck = error.fixtureFailureCheck;
    }
  } finally {
    try {
      await page?.close?.();
    } catch {
      status = "FAIL";
      code = "CLEANUP_FAILED";
      failureStage = "cleanup";
    }
    if (session !== undefined) {
      try {
        const finish = await session.finish();
        // prepare() removes its owned runtime on failure. A subsequent finish() then returns false.
        const cleanedDuringPrepare = finish === false && status === "FAIL" && failureStage === "prepare";
        cleaned = cleanedDuringPrepare || finish?.status === "FINISHED" || finish?.cleaned === true;
        if (!cleanedDuringPrepare && finish?.status !== "FINISHED") {
          status = "FAIL";
          code = finish?.status === "LIVE_BUDGET_EXHAUSTED" ? "BUDGET_EXHAUSTED"
            : finish?.status === "FAIL" ? errorCode({ code: finish?.errorCategory }) : "CLEANUP_FAILED";
          failureStage = "cleanup";
        }
        if (!cleaned) {
          status = "FAIL";
          code = "CLEANUP_FAILED";
          failureStage = "cleanup";
        }
      } catch {
        status = "FAIL";
        code = "CLEANUP_FAILED";
        failureStage = "cleanup";
      }
    }
  }

  const automation = sanitizeDesktopAutomationOutput({
    status,
    counts: outputCounts,
    booleans: { ...outputBooleans, cleaned },
    ...(Object.keys(outputIds).length ? { ids: outputIds } : {}),
    ...(Object.keys(outputHashes).length ? { hashes: outputHashes } : {})
  });
  return {
    schemaVersion: 1, scenario: gapsMode ? GAPS_SCENARIO : SCENARIO, status, evidenceStatus: "LIVE_PARTIAL",
    ...(code === null ? {} : {
      errorCategory: code, failureStage,
      ...(REALTIME_STATES.has(realtimeState) ? { realtimeState } : {}),
      ...(status === "FAIL" && code === "TASK_ORIGIN_INVALID" && failureStage === "task-input"
        && TASK_INPUT_FAILURE_CHECKS.has(taskInputFailureCheck) ? { taskInputFailureCheck } : {}),
      ...(status === "FAIL" && code === "FIXTURE_INVALID" && failureStage === "task-completion"
        && FIXTURE_FAILURE_CHECKS.has(fixtureFailureCheck) ? { fixtureFailureCheck } : {}),
      ...(status === "FAIL" && code === "TIMEOUT" && failureStage === "task-input" && taskInputObservation
        ? { taskInputObservation } : {}),
      ...(status === "FAIL" && failureStage === "task-completion" && taskCompletionObservation
        ? { taskCompletionObservation } : {})
    }),
    deviceNodeRestarts: restarts, cleaned, normalQuitCompleted: outputBooleans.normalQuitCompleted, automation
  };
}

export function unreadNotificationCount(notifications) {
  return notifications.filter((row) => row.Status === 0 || row.Status === 1).length;
}
function showsOnlyCompletedTask(ui, taskId) {
  return ui[ID.tasks] === 0 && ui[ID.terminalTaskCount] === 1
    && sameGuid(ui[ID.terminalTaskId], taskId) && ui[ID.terminalTaskStatus] === "succeeded";
}
async function proveTargetedGaps({
  session, page, setPage, setFailureStage, observeRealtimeState, port, connect, dependencies, readFacts, sleep, signal, getOwnedDesktop,
  expectedRendererUrl, expectedExecutable, terminateDesktop, completedFacts, conversationId, identity, allowedRoot,
  databasePath, salt, outputCounts, outputBooleans, outputIds, outputHashes,
  initialSessionId
}) {
  setFailureStage("signalr-catch-up");
  const notifications = completedFacts.notifications;
  if (!Array.isArray(notifications) || notifications.length < 1 || notifications.length > 4
      || notifications.some((row) => !plain(row) || row.TaskId !== identity.taskId || !UUID.test(row.Id ?? ""))) {
    throw fail("SCENARIO_FAILED");
  }
  const notificationIds = new Set(notifications.map((row) => row.Id.toLowerCase()));
  if (notificationIds.size !== notifications.length) throw fail("UNEXPECTED_DUPLICATE");
  const unreadCount = unreadNotificationCount(notifications);
  if (notifications.filter((row) => row.Type === "task.completed" && (row.Status === 0 || row.Status === 1)).length !== 1) {
    throw fail("TASK_ORIGIN_INVALID");
  }
  outputCounts.notificationCount = unreadCount;

  const resumeStatus = await page.resumeSignalR();
  if (resumeStatus !== "connected" || await page.getSignalRState() !== "connected") {
    throw fail("UI_OPERATION_UNAVAILABLE");
  }
  const caughtUp = await poll(async () => await readTerminalUi(createDesktopAutomationDriver({ page }), [
    ID.app, ID.signalr, ID.realtime, ID.conversation, ID.tasks, ID.terminalTaskCount,
    ID.terminalTaskId, ID.terminalTaskStatus, ID.notificationCount, ID.completedNotificationCount, ID.artifactCount, ID.artifactRestoreStatus
  ], observeRealtimeState, true), (ui) => ui[ID.app] === "ready" && ui[ID.signalr] === "connected"
    && ui[ID.realtime] === "connected" && sameGuid(ui[ID.conversation], conversationId)
    && showsOnlyCompletedTask(ui, identity.taskId)
    && ui[ID.notificationCount] === unreadCount && ui[ID.completedNotificationCount] === 1
    && ui[ID.artifactRestoreStatus] === "complete", 120_000, sleep, signal);
  const refreshedFacts = await readFacts({ databasePath, conversationId, allowedRoot });
  if (!factSnapshot(refreshedFacts) || refreshedFacts.conversationCount !== 1) throw fail("TASK_ORIGIN_INVALID");
  if (!sameIdentity(identity, identityOf(refreshedFacts), true)) throw fail("TASK_ORIGIN_INVALID");
  if (!Array.isArray(refreshedFacts.notifications) || refreshedFacts.notifications.length !== notifications.length) throw fail("TASK_ORIGIN_INVALID");
  if (refreshedFacts.messageProgress?.count !== completedFacts.messageProgress?.count) throw fail("TASK_ORIGIN_INVALID");
  validateCompleted(refreshedFacts, identity, conversationId, allowedRoot);
  outputBooleans.automaticRefresh = true;
  outputCounts.notificationCount = caughtUp[ID.notificationCount];
  outputCounts.conversationCount = refreshedFacts.conversationCount;
  outputCounts.messageCount = refreshedFacts.messageProgress.count;

  setFailureStage("rotation");
  const rotated = await poll(async () => {
    checkAbort(signal);
    const [facts, observation] = await Promise.all([
      readFacts({ databasePath, conversationId, allowedRoot }), session.observe(conversationId)
    ]);
    updateBudgets(observation, outputCounts, true);
    return Array.isArray(facts?.sessions) && facts.sessions.length === 2
      && validateRealtimeSessions(facts.sessions, conversationId, "rotated") ? { facts, observation } : null;
  }, Boolean, 120_000, sleep, signal);
  if (!rotated.facts.sessions.some((row) => row.Id === initialSessionId && row.Status === 2)) {
    throw fail("REALTIME_UNAVAILABLE");
  }
  const oldSession = rotated.facts.sessions.find((row) => row.Id === initialSessionId);
  const newSession = rotated.facts.sessions.find((row) => row.Status === 1 && row.EndedAtMs === null);
  if (!oldSession || !newSession || oldSession.Id === newSession.Id) throw fail("REALTIME_UNAVAILABLE");
  outputBooleans.oldSessionRotated = true;
  outputBooleans.newSessionConnected = true;
  outputIds.realtimeSessionIdHash = hashId(salt, newSession.Id);
  outputHashes.oldSessionIdSha256 = hashId(salt, oldSession.Id);
  outputHashes.newSessionIdSha256 = hashId(salt, newSession.Id);
  outputCounts.realtimeConnectionCount = rotated.facts.sessions.length;

  setFailureStage("normal-quit");
  const ownedBeforeQuit = getOwnedDesktop?.();
  assertOwnedDesktop(ownedBeforeQuit, expectedExecutable);
  await page.close();
  setPage(null);
  if (await terminateDesktop(ownedBeforeQuit, expectedExecutable) !== true) throw fail("PROCESS_ERROR");
  await poll(async () => ownedBeforeQuit.isRunning() ? null : true, Boolean, 30_000, sleep, signal);
  const endedBeforeRestore = await poll(async () => {
    const facts = await readFacts({ databasePath, conversationId, allowedRoot });
    return validateRealtimeSessions(facts?.sessions, conversationId, "ended-initial") ? facts : null;
  }, Boolean, 30_000, sleep, signal);
  if (endedBeforeRestore.sessions.some((row) => row.Status === 1 || row.EndedAtMs === null)) {
    throw fail("REALTIME_UNAVAILABLE");
  }
  setFailureStage("cold-start");
  const apiRestart = await session.restart("api");
  if (apiRestart?.status !== "RESTARTED" || apiRestart?.service !== "api") throw fail("PROCESS_ERROR");
  const desktopRestart = await session.restart("desktop");
  if (desktopRestart?.status !== "RESTARTED" || desktopRestart?.service !== "desktop") throw fail("PROCESS_ERROR");
  assertOwnedDesktop(getOwnedDesktop?.(), expectedExecutable);
  const restoredPage = await connect(port, dependencies, signal, expectedRendererUrl);
  if (!restoredPage || typeof restoredPage.readTestId !== "function"
      || typeof restoredPage.clickTestId !== "function" || typeof restoredPage.fillFixtureInput !== "function"
      || typeof restoredPage.pauseSignalR !== "function" || typeof restoredPage.resumeSignalR !== "function"
      || typeof restoredPage.getSignalRState !== "function" || typeof restoredPage.close !== "function") {
    throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
  }
  setPage(restoredPage);
  const restoreDriver = createDesktopAutomationDriver({ page: restoredPage });
  const restored = await poll(async () => {
    checkAbort(signal);
    const [ui, facts, observation] = await Promise.all([
      readTerminalUi(restoreDriver, [ID.app, ID.signalr, ID.realtime, ID.conversation, ID.messages, ID.tasks,
        ID.terminalTaskCount, ID.terminalTaskId, ID.terminalTaskStatus, ID.notificationCount, ID.completedNotificationCount,
        ID.artifactCount, ID.artifactRestoreStatus], observeRealtimeState, true),
      readFacts({ databasePath, conversationId, allowedRoot}),
      session.observe(conversationId)
    ]);
    updateBudgets(observation, outputCounts, true);
    if (persistedTaskFailure(facts?.tasks) !== null) throw fail("SCENARIO_FAILED");
    return ui[ID.app] === "ready" && ui[ID.signalr] === "connected"
      && ui[ID.realtime] === "connected" && sameGuid(ui[ID.conversation], conversationId)
      && showsOnlyCompletedTask(ui, identity.taskId)
      && ui[ID.notificationCount] === unreadCount && ui[ID.completedNotificationCount] === 1
      && ui[ID.artifactRestoreStatus] === "complete"
      && factSnapshot(facts) && facts.conversationCount === 1 && facts.tasks.length === 1
      && facts.executions.length === 1 && facts.inputs.length === 1
      && facts.notifications.length === notifications.length
      && validateRealtimeSessions(facts.sessions, conversationId, "restored")
      ? { ui, facts } : null;
  }, Boolean, 120_000, sleep, signal);
  if (!sameIdentity(identity, identityOf(restored.facts), true)) throw fail("UNEXPECTED_DUPLICATE");
  validateCompleted(restored.facts, identity, conversationId, allowedRoot);
  outputBooleans.conversationRestored = true;
  outputBooleans.noExtraConversation = restored.facts.conversationCount === 1;
  outputBooleans.noOrphanConnectedSession = validateRealtimeSessions(restored.facts.sessions, conversationId, "restored");
  outputCounts.conversationCount = restored.facts.conversationCount;
  outputCounts.realtimeConnectionCount = restored.facts.sessions.length;
  outputCounts.notificationCount = restored.ui[ID.notificationCount];

  const beforeContinuity = restored.facts.messageProgress;
  if (!plain(beforeContinuity) || !Number.isSafeInteger(beforeContinuity.maxSequence)
      || !Number.isSafeInteger(beforeContinuity.count)) throw fail("DATABASE_OBSERVATION_FAILED");
  if (await restoredPage.fillFixtureInput(CONTINUITY_MESSAGE) !== true) throw fail("UI_OPERATION_UNAVAILABLE");
  await clickUi(restoreDriver, ACTION.send);
  const continued = await poll(async () => {
    checkAbort(signal);
    const [ui, facts, observation] = await Promise.all([
      readUi(restoreDriver, [ID.conversation, ID.tasks, ID.terminalTaskCount, ID.terminalTaskId, ID.terminalTaskStatus,
        ID.messages, ID.realtime, ID.signalr], observeRealtimeState, true),
      readFacts({ databasePath, conversationId, allowedRoot }), session.observe(conversationId)
    ]);
    updateBudgets(observation, outputCounts, true);
    if (persistedTaskFailure(facts?.tasks) !== null) throw fail("SCENARIO_FAILED");
    if (facts?.tasks?.length > 1 || facts?.executions?.length > 1 || facts?.inputs?.length > 1) {
      throw fail("UNEXPECTED_DUPLICATE");
    }
    return factSnapshot(facts) && facts.conversationCount === 1 && facts.tasks.length === 1
      && facts.tasks[0].Status === SUCCEEDED_TASK && sameGuid(ui[ID.conversation], conversationId)
      && showsOnlyCompletedTask(ui, identity.taskId) && ui[ID.realtime] === "connected" && ui[ID.signalr] === "connected"
      && facts.messageProgress?.maxSequence > beforeContinuity.maxSequence
      && facts.messageProgress?.count > beforeContinuity.count
      && ui[ID.messages] > restored.ui[ID.messages] ? { ui, facts } : null;
  }, Boolean, 60_000, sleep, signal);
  if (!sameIdentity(identity, identityOf(continued.facts), true)
      || continued.facts.executions.length !== 1 || continued.facts.inputs.length !== 1
      || continued.facts.events.filter((event) => event.EventType === "task.completed").length !== 1) {
    throw fail("UNEXPECTED_DUPLICATE");
  }
  outputBooleans.messageSequenceContinues = true;
  outputCounts.messageCount = continued.facts.messageProgress.count;
  outputBooleans.noExtraConversation = continued.facts.conversationCount === 1;

  setFailureStage("normal-quit");
  const finalOwned = getOwnedDesktop?.();
  assertOwnedDesktop(finalOwned, expectedExecutable);
  await restoredPage.close();
  setPage(null);
  if (await terminateDesktop(finalOwned, expectedExecutable) !== true) throw fail("PROCESS_ERROR");
  await poll(async () => finalOwned.isRunning() ? null : true, Boolean, 30_000, sleep, signal);
  const finalFacts = await poll(async () => {
    const facts = await readFacts({ databasePath, conversationId, allowedRoot });
    return validateRealtimeSessions(facts?.sessions, conversationId, "ended") ? facts : null;
  }, Boolean, 30_000, sleep, signal);
  if (finalFacts.sessions.some((row) => row.Status === 1 || row.EndedAtMs === null)) throw fail("REALTIME_UNAVAILABLE");
  outputBooleans.normalQuitCompleted = true;
  outputBooleans.shutdownAcknowledged = true;
  outputBooleans.noOrphanConnectedSession = true;
  outputCounts.realtimeConnectionCount = finalFacts.sessions.length;
}

function updateBudgets(observation, counts, gapsMode = false) {
  const budgets = observation?.budgets;
  if (observation?.status !== "OBSERVED" || !plain(budgets?.limits) || !plain(budgets?.used)
      || budgets.limits.codexTasks !== 1 || budgets.limits.retries !== 1
      || !Number.isSafeInteger(budgets.used.codexTasks) || budgets.used.codexTasks < 0 || budgets.used.codexTasks > 1
      || !Number.isSafeInteger(budgets.used.retries) || budgets.used.retries < 0 || budgets.used.retries > 1
      || gapsMode && (budgets.limits.providerRequests !== 12
        || budgets.limits.realtimeConnections !== MAX_REALTIME_CONNECTIONS
        || !Number.isSafeInteger(budgets.used.providerRequests) || budgets.used.providerRequests < 0
        || budgets.used.providerRequests > 12
        || !Number.isSafeInteger(budgets.used.realtimeConnections) || budgets.used.realtimeConnections < 0
        || budgets.used.realtimeConnections > MAX_REALTIME_CONNECTIONS)
      || !Number.isSafeInteger(observation?.facts?.codexTasks)
      || observation.facts.codexTasks < 0 || observation.facts.codexTasks > 1) throw fail("BUDGET_EXHAUSTED");
  counts.codexTasks = Math.max(counts.codexTasks, budgets.used.codexTasks);
  counts.retries = Math.max(counts.retries, budgets.used.retries);
}

export function createDesktopProcessCapture(expectedExecutable, spawnProcess = childSpawn) {
  if (typeof expectedExecutable !== "string" || !isAbsolute(expectedExecutable) || typeof spawnProcess !== "function") {
    throw fail("INVALID_LIVE_CONFIGURATION");
  }
  let child;
  let duplicate = false;
  const trackedSpawn = (command, args, options) => {
    const spawned = spawnProcess(command, args, options);
    if (command === expectedExecutable) {
      if (child !== undefined && childRunning(child)) duplicate = true;
      else {
        child = spawned;
        duplicate = false;
      }
    }
    return spawned;
  };
  return Object.freeze({
    spawnProcess: trackedSpawn,
    getCurrent() {
      if (child === undefined) return null;
      return Object.freeze({
        pid: child.pid,
        executable: expectedExecutable,
        duplicate,
        isRunning: () => childRunning(child)
      });
    }
  });
}
function childRunning(child) {
  return child?.exitCode === null && child?.signalCode === null;
}
function assertOwnedDesktop(owned, expectedExecutable) {
  if (!plain(owned) || !Number.isSafeInteger(owned.pid) || owned.pid < 1
      || owned.executable !== expectedExecutable || owned.duplicate !== false
      || typeof owned.isRunning !== "function" || !owned.isRunning()) throw fail("PROCESS_ERROR");
}
const NORMAL_QUIT_JXA = [
  "ObjC.import('AppKit');",
  "function run(argv){",
  "if(argv.length!==2)return 'INVALID';",
  "const pid=Number(argv[0]);if(!Number.isSafeInteger(pid)||pid<1)return 'INVALID';",
  "const expected=argv[1];if(typeof expected!=='string'||expected.length===0)return 'INVALID';",
  "const app=$.NSRunningApplication.runningApplicationWithProcessIdentifier(pid);",
  "if(!app)return 'NOT_RUNNING';",
  "if(!app.executableURL||ObjC.unwrap(app.executableURL.path)!==expected)return 'IDENTITY_MISMATCH';",
  "return app.terminate?'TERMINATE_REQUESTED':'TERMINATE_REJECTED';",
  "}"
].join("");
export async function terminateOwnedDesktopNormally(owned, expectedExecutable, execFileImpl = childExecFile, platform = process.platform) {
  try { assertOwnedDesktop(owned, expectedExecutable); } catch { return false; }
  if (platform !== "darwin" || typeof execFileImpl !== "function") return false;
  return await new Promise((resolvePromise) => {
    try {
      execFileImpl("/usr/bin/osascript", ["-l", "JavaScript", "-e", NORMAL_QUIT_JXA,
        String(owned.pid), expectedExecutable], {
        encoding: "utf8", timeout: 10_000, maxBuffer: 4_096, windowsHide: true
      }, (error, stdout) => resolvePromise(error === null && stdout?.trim() === "TERMINATE_REQUESTED"));
    } catch {
      resolvePromise(false);
    }
  });
}

export function validateRealtimeSessions(sessions, conversationId, phase) {
  if (!Array.isArray(sessions) || sessions.length < 1 || sessions.length > MAX_REALTIME_CONNECTIONS
      || !UUID.test(conversationId ?? "")) return false;
  const seen = new Set();
  for (const row of sessions) {
    if (!plain(row) || !UUID.test(row.Id ?? "") || !sameGuid(row.ConversationId, conversationId)
        || !Number.isSafeInteger(row.Status) || row.Status < 0 || row.Status > 4
        || !Number.isSafeInteger(row.StartedAtMs) || row.StartedAtMs < 0
        || row.EndedAtMs !== null && (!Number.isSafeInteger(row.EndedAtMs) || row.EndedAtMs < 0)) return false;
    if (row.EndedAtMs !== null && row.EndedAtMs < row.StartedAtMs) return false;
    const id = row.Id.toLowerCase();
    if (seen.has(id)) return false;
    seen.add(id);
  }
  if (phase === "connected") {
    return sessions.length === 1 && sessions[0].Status === 1 && sessions[0].EndedAtMs === null;
  }
  if (phase === "rotated") {
    const old = sessions.find((row) => row.Status === 2 && row.EndedAtMs !== null);
    return sessions.length === 2 && old !== undefined
      && old.EndedAtMs - old.StartedAtMs >= ROTATION_AFTER_MS
      && sessions.filter((row) => row.Status === 1 && row.EndedAtMs === null).length === 1;
  }
  if (phase === "ended-initial") {
    return sessions.length === 2
      && sessions.filter((row) => row.Status === 2 && row.EndedAtMs !== null).length === 1
      && sessions.filter((row) => row.Status === 3 && row.EndedAtMs !== null).length === 1;
  }
  if (phase === "restored") {
    return sessions.length >= 3
      && sessions.filter((row) => row.Status === 1 && row.EndedAtMs === null).length === 1
      && sessions.some((row) => row.Status === 2 && row.EndedAtMs !== null)
      && sessions.every((row) => row.Status === 1 && row.EndedAtMs === null
        || [2, 3].includes(row.Status) && row.EndedAtMs !== null);
  }
  if (phase === "ended") {
    return sessions.length >= 2
      && sessions.some((row) => row.Status === 2 && row.EndedAtMs !== null)
      && sessions.some((row) => row.Status === 3 && row.EndedAtMs !== null)
      && sessions.every((row) => [2, 3].includes(row.Status) && row.EndedAtMs !== null);
  }
  return false;
}
export function selectPrimerMessage(normalizedMessages, baselineSequence, sessionId) {
  if (!Array.isArray(normalizedMessages) || normalizedMessages.length > 256
      || !Number.isSafeInteger(baselineSequence) || baselineSequence < 0 || !UUID.test(sessionId ?? "")) {
    throw fail("REALTIME_UNAVAILABLE");
  }
  const candidates = normalizedMessages.filter((message) => plain(message)
    && message.IsTypedSubmission === 1 && message.Role === 0 && message.InputModality === 1
    && Number.isSafeInteger(message.Sequence) && message.Sequence > baselineSequence);
  if (candidates.length > 1) throw fail("UNEXPECTED_DUPLICATE");
  const candidate = candidates[0];
  if (candidate === undefined) return null;
  if (!UUID.test(candidate.Id ?? "")) throw fail("TASK_ORIGIN_INVALID", "primer-id-invalid");
  if (!sameGuid(candidate.RealtimeSessionId, sessionId)) throw fail("REALTIME_UNAVAILABLE");
  return candidate.Status === 2 ? candidate : null;
}
async function readTerminalUi(driver, ids, observeRealtimeState, failOnRealtimeError = false) {
  const readinessIds = [ID.app, ID.terminalTaskCount];
  if (ids.includes(ID.realtime)) readinessIds.push(ID.realtime);
  const ready = await readUi(driver, readinessIds, observeRealtimeState, failOnRealtimeError);
  if (ready[ID.app] !== "ready" || ready[ID.terminalTaskCount] < 1) return {};
  return { ...ready, ...await readUi(driver, ids.filter((id) => !readinessIds.includes(id))) };
}
async function readUi(driver, ids, observeRealtimeState, failOnRealtimeError = false) {
  const result = await driver.run({ action: "read-state", testIds: ids });
  if (result?.status !== "PASS" || !Array.isArray(result.states)) throw fail("UI_OPERATION_UNAVAILABLE");
  const states = Object.fromEntries(result.states.map((item) => [item.testId, item.value]));
  if (ids.includes(ID.realtime)) {
    observeRealtimeState?.(states[ID.realtime]);
    if (failOnRealtimeError && states[ID.realtime] === "error") throw fail("REALTIME_UNAVAILABLE");
  }
  return states;
}
async function clickUi(driver, testId) {
  const result = await driver.run({ action: "click-test-id", testId });
  if (result?.status !== "PASS") throw fail("UI_OPERATION_UNAVAILABLE");
}
async function poll(read, ready, timeoutMs, sleep, signal) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    checkAbort(signal);
    const value = await read();
    if (ready(value)) return value;
    await sleep(1_000, signal);
  }
  throw fail("TIMEOUT");
}
export function normalizeFixedUiValue(testId, value) {
  if (testId === ID.delegateToolAdvertised) {
    if (value === 0 || value === "0") return 0;
    if (value === 1 || value === "1") return 1;
    return "unavailable";
  }
  if ([ID.delegateTextResponseCount, ID.delegateToolResponseCount, ID.delegateSdkCallCount,
    ID.delegateIpcStartCount, ID.delegateIpcSuccessCount, ID.delegateIpcErrorCount].includes(testId)) {
    if (Number.isSafeInteger(value) && value >= 0 && value <= 128) return value;
    if (typeof value === "string" && /^(0|[1-9][0-9]*)$/.test(value.trim())) {
      const count = Number(value.trim());
      if (Number.isSafeInteger(count) && count <= 128) return count;
    }
    return "unavailable";
  }
  if (testId === ID.delegateIpcLastErrorCategory) {
    if (typeof value !== "string" || value.length === 0) return "unavailable";
    return DELEGATE_IPC_ERROR_CATEGORIES.has(value) ? value : "unknown";
  }
  if ([ID.messages, ID.tasks, ID.terminalTaskCount, ID.artifactCount, ID.notificationCount, ID.completedNotificationCount,
    ID.remoteTrackCount, ID.approvalCount].includes(testId)) {
    if (typeof value === "string" && /^(0|[1-9][0-9]*)$/.test(value.trim())) {
      const count = Number(value.trim());
      if (Number.isSafeInteger(count)) return count;
    }
  }
  return value;
}
export function copySqliteRows(rows) {
  if (!Array.isArray(rows)) throw fail("DATABASE_OBSERVATION_FAILED");
  return rows.map((row) => {
    if (row === null || typeof row !== "object" || Array.isArray(row)) throw fail("DATABASE_OBSERVATION_FAILED");
    const prototype = Object.getPrototypeOf(row);
    if (prototype !== null && prototype !== Object.prototype) throw fail("DATABASE_OBSERVATION_FAILED");
    return { ...row };
  });
}
function factSnapshot(value) {
  return plain(value) && Array.isArray(value.tasks) && value.tasks.length <= 2
    && Array.isArray(value.executions) && value.executions.length <= 2
    && Array.isArray(value.inputs) && value.inputs.length <= 2
    && Array.isArray(value.events) && value.events.length <= 128;
}
export function validatePending(facts, conversationId, allowedRoot) {
  if (!factSnapshot(facts) || facts.tasks.length !== 1 || facts.executions.length !== 1 || facts.inputs.length !== 1) {
    throw fail("USER_INPUT_INVALID");
  }
  const task = facts.tasks[0];
  const execution = facts.executions[0];
  const input = facts.inputs[0];
  if (!sameGuid(task.ConversationId, conversationId) || task.WorkerKind !== 2 || task.RealtimeSourceCount !== 1) {
    throw fail("TASK_ORIGIN_INVALID", "pending-origin-invalid");
  }
  if (task.Status !== PENDING_TASK) throw fail("TASK_ORIGIN_INVALID", "pending-state-invalid");
  if (!readOnlyEnvelope(task.CapabilityEnvelopeJson, allowedRoot)) {
    throw fail("TASK_ORIGIN_INVALID", "pending-envelope-invalid");
  }
  if (execution.TaskId !== task.Id || execution.WorkerKind !== 2) {
    throw fail("TASK_ORIGIN_INVALID", "pending-origin-invalid");
  }
  if (execution.Status !== PENDING_EXECUTION) throw fail("TASK_ORIGIN_INVALID", "pending-state-invalid");
  if (!execution.CodexThreadId || !execution.CodexTurnId) {
    throw fail("TASK_ORIGIN_INVALID", "pending-origin-invalid");
  }
  if (input.TaskId !== task.Id || input.ExecutionId !== execution.Id) {
    throw fail("TASK_ORIGIN_INVALID", "pending-origin-invalid");
  }
  if (input.Status !== PENDING_INPUT) throw fail("TASK_ORIGIN_INVALID", "pending-state-invalid");
  if (!validQuestion(input.QuestionsJson)) throw fail("TASK_ORIGIN_INVALID", "pending-question-invalid");
}
function persistedTaskFailure(tasks) {
  if (!Array.isArray(tasks)) return null;
  for (const task of tasks) {
    if (!plain(task) || ![8, 9].includes(task.Status)) continue;
    return "SCENARIO_FAILED";
  }
  return null;
}
function diagnosticCount(value, max = 128) {
  return Number.isSafeInteger(value) && value >= 0 && value <= max ? value : undefined;
}
function diagnosticTaskState(value) {
  if (!Number.isSafeInteger(value)) return "other";
  return new Map([
    [0, "queued"], [2, "running"], [3, "waiting-approval"], [4, "waiting-input"],
    [7, "succeeded"], [8, "failed"], [9, "cancelled"]
  ]).get(value) ?? "other";
}
function diagnosticExecutionState(value) {
  if (!Number.isSafeInteger(value)) return "other";
  return new Map([
    [1, "running"], [2, "waiting-approval"], [4, "succeeded"], [5, "failed"],
    [6, "cancelled"], [7, "waiting-input"]
  ]).get(value) ?? "other";
}
function diagnosticInputState(value) {
  if (!Number.isSafeInteger(value)) return "other";
  return new Map([[0, "pending"], [1, "answered"], [2, "cleared"], [3, "expired"]]).get(value) ?? "other";
}
function diagnosticTaskErrorCode(value) {
  if (value === null || value === undefined) return "absent";
  return typeof value === "string" && TASK_ERROR_CODES.has(value) ? value : "other";
}
function diagnosticTaskEventCount(events, eventType) {
  if (!Array.isArray(events)) return 0;
  return events.slice(0, 128).filter((event) => plain(event) && event.EventType === eventType).length;
}
function observeTaskCompletion(facts) {
  const task = Array.isArray(facts?.tasks) && facts.tasks.length === 1 ? facts.tasks[0] : undefined;
  const execution = Array.isArray(facts?.executions) && facts.executions.length === 1 ? facts.executions[0] : undefined;
  const input = Array.isArray(facts?.inputs) && facts.inputs.length === 1 ? facts.inputs[0] : undefined;
  const events = facts?.events;
  return {
    taskState: task ? diagnosticTaskState(task.Status) : "absent",
    executionState: execution ? diagnosticExecutionState(execution.Status) : "absent",
    inputState: input ? diagnosticInputState(input.Status) : "absent",
    taskErrorCode: diagnosticTaskErrorCode(task?.ErrorCode),
    continuationStartingCount: diagnosticTaskEventCount(events, "codex.turn.starting"),
    continuationStartedCount: diagnosticTaskEventCount(events, "codex.turn.started"),
    taskCompletedCount: diagnosticTaskEventCount(events, "task.completed"),
    taskFailedCount: diagnosticTaskEventCount(events, "task.failed")
  };
}
function diagnosticMessageEnum(value, values, nullable = false) {
  if (nullable && value === null) return "absent";
  if (!Number.isSafeInteger(value)) return "unknown";
  return values[value] ?? "unknown";
}
function diagnosticDelegateIpcCount(value) {
  return Number.isSafeInteger(value) && value >= 0 && value <= 128 ? value : "unavailable";
}
function diagnosticDelegateIpcErrorCategory(value) {
  return typeof value === "string" && DELEGATE_IPC_ERROR_CATEGORIES.has(value) ? value
    : value === undefined || value === null || value === "" ? "unavailable" : "unknown";
}
function diagnosticLastMessage(messages) {
  if (!Array.isArray(messages) || messages.length > 256) return {
    lastMessageRole: "unknown",
    lastMessageInputModality: "unknown",
    lastMessageOutputModality: "unknown",
    lastMessageStatus: "unknown"
  };
  if (messages.length === 0) return {
    lastMessageRole: "absent",
    lastMessageInputModality: "absent",
    lastMessageOutputModality: "absent",
    lastMessageStatus: "absent"
  };
  const message = messages.at(-1);
  if (!plain(message)) return {
    lastMessageRole: "unknown",
    lastMessageInputModality: "unknown",
    lastMessageOutputModality: "unknown",
    lastMessageStatus: "unknown"
  };
  return {
    lastMessageRole: diagnosticMessageEnum(message.Role, ["user", "assistant", "tool", "system"]),
    lastMessageInputModality: diagnosticMessageEnum(message.InputModality, ["voice", "typedText", "image", "tool"], true),
    lastMessageOutputModality: diagnosticMessageEnum(message.OutputModality, ["audio", "text", "audioWithTranscript"], true),
    lastMessageStatus: diagnosticMessageEnum(message.Status, ["pending", "streaming", "completed", "interrupted", "failed"])
  };
}
function observeTaskInput(ui, facts) {
  if (!plain(ui) || !plain(facts) || !Array.isArray(facts.tasks) || !Array.isArray(facts.executions)
      || !Array.isArray(facts.inputs) || !Array.isArray(facts.approvals) || facts.tasks.length > 128
      || facts.executions.length > 128 || facts.inputs.length > 128 || facts.approvals.length > 128) return undefined;
  const counts = [
    diagnosticCount(ui[ID.tasks]), diagnosticCount(facts.tasks.length),
    diagnosticCount(facts.executions.length), diagnosticCount(facts.inputs.length),
    diagnosticCount(facts.approvals.length), diagnosticCount(facts.messageProgress?.count, 1_000_000)
  ];
  if (counts.some((count) => count === undefined)) return undefined;
  const task = facts.tasks.length === 1 ? facts.tasks[0] : undefined;
  const execution = facts.executions.length === 1 ? facts.executions[0] : undefined;
  const input = facts.inputs.length === 1 ? facts.inputs[0] : undefined;
  return {
    uiTaskCount: counts[0],
    uiInputState: ["ready", "pending"].includes(ui[ID.userInput]) ? ui[ID.userInput] : "unknown",
    dbTaskCount: counts[1],
    dbExecutionCount: counts[2],
    dbInputCount: counts[3],
    dbApprovalCount: counts[4],
    taskKind: !task ? "absent" : task.WorkerKind === 2 ? "codex"
      : Number.isSafeInteger(task.WorkerKind) ? "other" : "unknown",
    taskState: task ? diagnosticTaskState(task.Status) : "absent",
    executionState: execution ? diagnosticExecutionState(execution.Status) : "absent",
    inputState: input ? diagnosticInputState(input.Status) : "absent",
    messageCount: counts[5],
    codexThreadPresent: typeof facts.executions[0]?.CodexThreadId === "string" && facts.executions[0].CodexThreadId.length > 0,
    codexTurnPresent: typeof facts.executions[0]?.CodexTurnId === "string" && facts.executions[0].CodexTurnId.length > 0,
    eventCount: Array.isArray(facts.events) ? Math.min(facts.events.length, 128) : 0,
    delegateToolAdvertised: normalizeFixedUiValue(ID.delegateToolAdvertised, ui[ID.delegateToolAdvertised]),
    delegateTextResponseCount: diagnosticDelegateIpcCount(ui[ID.delegateTextResponseCount]),
    delegateToolResponseCount: diagnosticDelegateIpcCount(ui[ID.delegateToolResponseCount]),
    delegateSdkCallCount: diagnosticDelegateIpcCount(ui[ID.delegateSdkCallCount]),
    delegateIpcStartCount: diagnosticDelegateIpcCount(ui[ID.delegateIpcStartCount]),
    delegateIpcSuccessCount: diagnosticDelegateIpcCount(ui[ID.delegateIpcSuccessCount]),
    delegateIpcErrorCount: diagnosticDelegateIpcCount(ui[ID.delegateIpcErrorCount]),
    delegateIpcLastErrorCategory: diagnosticDelegateIpcErrorCategory(ui[ID.delegateIpcLastErrorCategory]),
    ...diagnosticLastMessage(facts.normalizedMessages)
  };
}
function attachmentReadPayload(payload) {
  return plain(payload) && Object.keys(payload).length === 2
    && payload.kind === "attachmentRead" && payload.attachmentIndex === 0;
}
export function hasConfirmedAttachmentRead(events, turnId) {
  if (!Array.isArray(events) || typeof turnId !== "string" || !turnId) return false;
  const reads = events.filter((event) => event?.EventType === "codex.progress"
    && event.ClientEventId === "codex-attachment-read:" + turnId + ":0");
  if (reads.length !== 1) return false;
  try { return attachmentReadPayload(JSON.parse(reads[0].PayloadJson)); } catch { return false; }
}
export function validateCompleted(facts, identity, conversationId, allowedRoot) {
  if (!factSnapshot(facts) || facts.tasks.length !== 1 || facts.executions.length !== 1 || facts.inputs.length !== 1) {
    throw fail("UNEXPECTED_DUPLICATE");
  }
  const task = facts.tasks[0];
  const execution = facts.executions[0];
  const input = facts.inputs[0];
  if (!validateContinuationAudit(facts.events, input, execution)) throw fail("TASK_ORIGIN_INVALID");
  if (!sameGuid(task.ConversationId, conversationId) || task.WorkerKind !== 2 || task.Status !== SUCCEEDED_TASK
      || !readOnlyEnvelope(task.CapabilityEnvelopeJson, allowedRoot)
      || execution.TaskId !== task.Id || execution.WorkerKind !== 2 || execution.Status !== SUCCEEDED_EXECUTION
      || input.TaskId !== task.Id || input.ExecutionId !== execution.Id || input.Status !== ANSWERED_INPUT
      || task.Id !== identity.taskId || execution.Id !== identity.executionId
      || execution.CodexThreadId !== identity.threadId || execution.CodexTurnId === identity.turnId) {
    throw fail("TASK_ORIGIN_INVALID");
  }
  if (!validAlphaAnswer(input.QuestionsJson, input.AnswersJson)) throw fail("USER_INPUT_INVALID");
}
export function validateContinuationAudit(events, input, execution) {
  if (!Array.isArray(events) || !plain(input) || !plain(execution)) return false;
  const starts = [];
  const started = [];
  let completed = 0;
  for (const event of events) {
    if (!plain(event)) return false;
    if (event.EventType === "task.completed") completed += 1;
    if (event.EventType !== "codex.turn.starting" && event.EventType !== "codex.turn.started") continue;
    if (!Object.hasOwn(event, "PayloadJson")) continue;
    let payload;
    try { payload = JSON.parse(event.PayloadJson); } catch { return false; }
    if (!plain(payload) || field(payload, "ContinuationInputId") === undefined) continue;
    (event.EventType === "codex.turn.starting" ? starts : started).push({ event, payload });
  }
  if (starts.length !== 1 || started.length !== 1 || completed !== 1) return false;
  const inputId = String(input.Id);
  const thread = String(input.ThreadId);
  const oldTurn = String(input.TurnId);
  const start = starts[0];
  const done = started[0];
  const newTurn = field(done.payload, "NewTurnId");
  const expectedClientId = "codex-continuation-starting:" + inputId.replaceAll("-", "").toLowerCase();
  return exactPayloadKeys(start.payload, ["continuationInputId", "threadId", "previousTurnId", "newTurnId"])
    && exactPayloadKeys(done.payload, ["continuationInputId", "threadId", "previousTurnId", "newTurnId"])
    && field(start.payload, "NewTurnId") === null
    && sameGuid(field(start.payload, "ContinuationInputId"), inputId)
    && sameGuid(field(done.payload, "ContinuationInputId"), inputId)
    && field(start.payload, "ThreadId") === thread && field(done.payload, "ThreadId") === thread
    && field(start.payload, "PreviousTurnId") === oldTurn && field(done.payload, "PreviousTurnId") === oldTurn
    && eventClientId(start.event) === expectedClientId
    && typeof newTurn === "string" && newTurn.length > 0 && newTurn !== oldTurn
    && execution.CodexThreadId === thread && execution.CodexTurnId === newTurn;
}
function exactPayloadKeys(payload, expected) {
  const actual = Object.keys(payload).sort();
  const keys = [...expected].sort();
  return actual.length === keys.length && actual.every((key, index) => key === keys[index]);
}
function eventClientId(event) { return field(event, "ClientEventId"); }
function sameGuid(left, right) { return typeof left === "string" && typeof right === "string" && left.toLowerCase() === right.toLowerCase(); }
function identityOf(facts) {
  const task = facts.tasks[0];
  const execution = facts.executions[0];
  const input = facts.inputs[0];
  return {
    taskId: task.Id, executionId: execution.Id, threadId: execution.CodexThreadId,
    turnId: execution.CodexTurnId, inputId: input.Id, requestId: input.RequestId
  };
}
function sameIdentity(left, right, allowTurnChange = false) {
  return ["taskId", "executionId", "threadId", "inputId", "requestId", ...(allowTurnChange ? [] : ["turnId"])]
    .every((key) => left[key] === right[key]);
}
export function validQuestion(json) {
  const questions = jsonValue(json);
  if (!Array.isArray(questions) || questions.length !== 1) return false;
  const question = questions[0];
  const options = field(question, "Options");
  if (field(question, "IsSecret") !== false || !Array.isArray(options) || options.length !== 2) return false;
  const labels = options.map((item) => field(item, "Label")).sort();
  return labels[0] === "alpha" && labels[1] === "beta" && typeof field(question, "Id") === "string";
}
function validAlphaAnswer(questionsJson, answersJson) {
  const questions = jsonValue(questionsJson);
  const answers = jsonValue(answersJson);
  if (!Array.isArray(questions) || questions.length !== 1 || !plain(answers)) return false;
  const questionId = field(questions[0], "Id");
  const answer = answers[questionId];
  const values = field(answer, "Answers");
  return Object.keys(answers).length === 1 && Array.isArray(values) && values.length === 1 && values[0] === "alpha";
}
function readOnlyEnvelope(json, allowedRoot) {
  const value = jsonValue(json);
  const roots = field(value, "AllowedRoots");
  return field(value, "ReadFiles") === true && field(value, "WriteFiles") === false
    && field(value, "RunCommands") === false && field(value, "Network") === false
    && Array.isArray(roots) && roots.length === 1 && roots[0] === allowedRoot;
}
function jsonValue(value) {
  try { return typeof value === "string" ? JSON.parse(value) : value; } catch { return null; }
}
function assertFixturePath(path, allowedRoot) {
  const rel = relative(resolve(allowedRoot), resolve(path));
  if (rel !== FIXTURE_NAME || rel.startsWith(".." + sep) || isAbsolute(rel) || basename(path) !== FIXTURE_NAME) {
    throw fail("FIXTURE_INVALID");
  }
}
function hashId(salt, id) {
  if (typeof salt !== "string" || salt.length < 32 || typeof id !== "string" || id.length === 0) throw fail("SCENARIO_FAILED");
  return createHmac("sha256", salt).update(id).digest("hex");
}
async function fixtureHash(path, root) {
  assertFixturePath(path, root);
  let stat;
  try { stat = await lstat(path); } catch { throw fail("FIXTURE_INVALID"); }
  if (!stat.isFile() || stat.isSymbolicLink() || (stat.mode & 0o077) !== 0) throw fail("FIXTURE_INVALID");
  let bytes;
  try { bytes = await readFile(path); } catch { throw fail("FIXTURE_INVALID"); }
  if (bytes.length > 4_096) throw fail("FIXTURE_INVALID");
  return createHash("sha256").update(bytes).digest("hex");
}
async function fixtureValue(path, root) {
  const sha256 = await fixtureHash(path, root);
  let parsed;
  try { parsed = JSON.parse(await readFile(path, "utf8")); } catch { throw fail("FIXTURE_INVALID"); }
  if (!plain(parsed) || parsed.schemaVersion !== 1 || !UUID.test(parsed.nonce ?? "")) throw fail("FIXTURE_INVALID");
  return { nonce: parsed.nonce, sha256 };
}
export async function readDatabaseFacts({ databasePath, conversationId, taskId }) {
  if (conversationId !== null && conversationId !== undefined && !UUID.test(conversationId)
      || taskId !== undefined && (!UUID.test(taskId) || !UUID.test(conversationId ?? ""))) {
    throw fail("DATABASE_OBSERVATION_FAILED");
  }
  let db;
  try {
    const { DatabaseSync } = await import("node:sqlite");
    db = new DatabaseSync(databasePath, { readOnly: true });
    db.exec("PRAGMA query_only=ON");
    db.exec("BEGIN DEFERRED");
    const conversationCount = Number(db.prepare("SELECT COUNT(*) AS Count FROM Conversations").get().Count);
    if (conversationId === null || conversationId === undefined) {
      const existing = copySqliteRows(db.prepare("SELECT Id FROM Tasks ORDER BY CreatedAtMs,Id LIMIT 2").all());
      const messageRow = db.prepare(
        "SELECT COUNT(*) AS Count,COALESCE(MAX(Sequence),0) AS MaxSequence FROM Messages"
      ).get();
      const messageProgress = {
        count: Number(messageRow.Count),
        maxSequence: Number(messageRow.MaxSequence)
      };
      db.exec("COMMIT");
      return {
        tasks: existing, executions: [], inputs: [], events: [], sessions: [], notifications: [],
        conversationCount, messageProgress
      };
    }
    const sessions = copySqliteRows(db.prepare(
      "SELECT Id,ConversationId,Status,StartedAtMs,EndedAtMs FROM RealtimeSessions WHERE ConversationId=? COLLATE NOCASE ORDER BY StartedAtMs,Id"
    ).all(conversationId));
    const messageRow = db.prepare(
      "SELECT COUNT(*) AS Count,COALESCE(MAX(Sequence),0) AS MaxSequence FROM Messages WHERE ConversationId=? COLLATE NOCASE"
    ).get(conversationId);
    const messageProgress = {
      count: Number(messageRow.Count),
      maxSequence: Number(messageRow.MaxSequence)
    };
    const normalizedMessages = copySqliteRows(db.prepare(
      "SELECT Id,Role,InputModality,OutputModality,Status,RealtimeSessionId,Sequence," +
      "ClientRequestId IS NOT NULL AS IsTypedSubmission FROM Messages " +
      "WHERE ConversationId=? COLLATE NOCASE ORDER BY Sequence DESC LIMIT 256"
    ).all(conversationId)).reverse();
    const taskDetailStatement = db.prepare(
      "SELECT t.Id,t.ConversationId,t.CreatedByMessageId,t.WorkerKind,t.Status,t.ErrorCode,t.CapabilityEnvelopeJson,t.ResultSummary," +
      "(SELECT COUNT(*) FROM Messages m WHERE m.Id=t.CreatedByMessageId AND m.ConversationId=t.ConversationId AND m.RealtimeSessionId IS NOT NULL) AS RealtimeSourceCount " +
      "FROM Tasks t WHERE t.ConversationId=? COLLATE NOCASE AND t.Id=? COLLATE NOCASE ORDER BY t.CreatedAtMs,t.Id LIMIT 2"
    );
    const taskSummaries = taskId === undefined ? copySqliteRows(db.prepare(
      "SELECT Id,ConversationId,CreatedByMessageId,WorkerKind,Status FROM Tasks " +
      "WHERE ConversationId=? COLLATE NOCASE ORDER BY CreatedAtMs,Id LIMIT 17"
    ).all(conversationId)) : [];
    const tasks = taskId !== undefined
      ? copySqliteRows(taskDetailStatement.all(conversationId, taskId)) : taskSummaries;
    if (taskId !== undefined && tasks.length > 1) throw fail("DATABASE_OBSERVATION_FAILED");
    if (tasks.length === 0 || (taskId === undefined && taskSummaries.length !== 1)) {
      const notifications = copySqliteRows(db.prepare(
        "SELECT n.Id,n.TaskId,n.Type,n.Status,n.ApprovalId FROM Notifications n " +
        "JOIN Tasks t ON t.Id=n.TaskId WHERE t.ConversationId=? COLLATE NOCASE ORDER BY n.CreatedAtMs,n.Id LIMIT 256"
      ).all(conversationId));
      db.exec("COMMIT");
      return {
        tasks: taskId === undefined ? taskSummaries : tasks,
        executions: [], inputs: [], approvals: [], events: [], sessions, notifications,
        conversationCount, messageProgress, normalizedMessages
      };
    }
    const selectedTaskId = tasks[0].Id;
    const detailedTasks = taskId === undefined
      ? copySqliteRows(taskDetailStatement.all(conversationId, selectedTaskId)) : tasks;
    if (detailedTasks.length !== 1) throw fail("DATABASE_OBSERVATION_FAILED");
    const executions = copySqliteRows(db.prepare(
      "SELECT e.Id,e.TaskId,e.WorkerKind,e.Status,e.CodexThreadId,e.CodexTurnId,e.ArtifactManifestJson,e.DeviceId," +
      "d.Status AS DeviceStatus,d.LastSeenAtMs AS DeviceLastSeenAtMs FROM TaskExecutions e " +
      "LEFT JOIN Devices d ON d.Id=e.DeviceId WHERE e.TaskId=? COLLATE NOCASE ORDER BY e.StartedAtMs,e.Id"
    ).all(selectedTaskId));
    const inputs = copySqliteRows(db.prepare(
      "SELECT Id,TaskId,ExecutionId,RequestId,RequestIdIsString,ThreadId,TurnId,QuestionsJson,AnswersJson,Status FROM TaskUserInputRequests WHERE TaskId=? COLLATE NOCASE ORDER BY CreatedAtMs,Id"
    ).all(selectedTaskId));
    const notifications = copySqliteRows(db.prepare(
      "SELECT Id,TaskId,Type,Status,ApprovalId FROM Notifications WHERE TaskId=? COLLATE NOCASE ORDER BY CreatedAtMs,Id LIMIT 256"
    ).all(selectedTaskId));
    const approvals = copySqliteRows(db.prepare(
      "SELECT Id,TaskId,ExecutionId,Kind,Status,Scope,RequestedActionJson FROM Approvals WHERE TaskId=? COLLATE NOCASE ORDER BY CreatedAtMs,Id LIMIT 128"
    ).all(selectedTaskId));
    const rawEvents = [
      ...copySqliteRows(db.prepare("SELECT EventType,ClientEventId,CASE WHEN EventType='task.failed' THEN NULL ELSE PayloadJson END AS PayloadJson FROM TaskEvents WHERE TaskId=? COLLATE NOCASE AND EventType IN ('codex.turn.starting','codex.turn.started','task.failed') ORDER BY Sequence LIMIT 128").all(selectedTaskId)),
      ...copySqliteRows(db.prepare("SELECT EventType,ClientEventId,PayloadJson FROM TaskEvents WHERE TaskId=? COLLATE NOCASE AND EventType='codex.progress' AND ClientEventId GLOB 'codex-attachment-read:*' ORDER BY Sequence LIMIT 128").all(selectedTaskId)),
      ...copySqliteRows(db.prepare("SELECT EventType,ClientEventId FROM TaskEvents WHERE TaskId=? COLLATE NOCASE AND EventType IN ('task.completed','task.succeeded','task.cancellationRequested') ORDER BY Sequence LIMIT 128").all(selectedTaskId))
    ];
    if (rawEvents.length > 128) throw fail("DATABASE_OBSERVATION_FAILED");
    const events = rawEvents.map((event) => {
      const metadata = { EventType: event.EventType };
      if (event.ClientEventId !== undefined) metadata.ClientEventId = event.ClientEventId;
      if (event.PayloadJson === undefined || event.PayloadJson === null) return metadata;
      if (typeof event.PayloadJson !== "string") throw fail("DATABASE_OBSERVATION_FAILED");
      let payload;
      try { payload = JSON.parse(event.PayloadJson); } catch { throw fail("DATABASE_OBSERVATION_FAILED"); }
      if ((plain(payload) && field(payload, "ContinuationInputId") !== undefined)
          || (event.EventType === "codex.progress" && attachmentReadPayload(payload))) {
        metadata.PayloadJson = event.PayloadJson;
      }
      return metadata;
    });
    db.exec("COMMIT");
    return {
      tasks: detailedTasks, executions, inputs, approvals, events, sessions, notifications,
      conversationCount, messageProgress, normalizedMessages
    };
  } catch {
    throw fail("DATABASE_OBSERVATION_FAILED");
  } finally {
    try { db?.close(); } catch { /* no raw error */ }
  }
}
class CdpConnection {
  #socket;
  #deadline;
  #signal;
  #id = 1;
  #pending = new Map();
  #open = false;
  #closed = false;
  constructor(socket, deadline, signal) {
    this.#socket = socket;
    this.#deadline = deadline;
    this.#signal = signal;
    socket.addEventListener("message", (event) => { void this.#message(event); });
    socket.addEventListener("error", () => this.#rejectAll());
    socket.addEventListener("close", () => { this.#closed = true; this.#rejectAll(); });
  }
  finishReadiness() { this.#deadline = null; }
  async open() {
    checkAbort(this.#signal);
    if (this.#socket.readyState === 1) { this.#open = true; return; }
    await new Promise((resolvePromise, rejectPromise) => {
      let timer;
      const cleanup = () => {
        clearTimeout(timer);
        this.#socket.removeEventListener?.("open", onOpen);
        this.#socket.removeEventListener?.("error", onError);
        this.#signal?.removeEventListener("abort", onAbort);
      };
      const finish = (error) => {
        cleanup();
        if (error) rejectPromise(error);
        else resolvePromise();
      };
      const onOpen = () => { this.#open = true; finish(); };
      const onError = () => finish(fail("DESKTOP_DEBUGGER_UNAVAILABLE"));
      const onAbort = () => {
        try { this.#socket.close(); } catch { /* suppressed */ }
        finish(fail("INTERRUPTED"));
      };
      this.#socket.addEventListener("open", onOpen, { once: true });
      this.#socket.addEventListener("error", onError, { once: true });
      this.#signal?.addEventListener("abort", onAbort, { once: true });
      timer = setTimeout(() => finish(fail("DESKTOP_DEBUGGER_UNAVAILABLE")), debuggerTimeLeft(this.#deadline));
      if (this.#signal?.aborted) onAbort();
    });
  }
  async command(method, params) {
    if (!this.#open || this.#closed
        || !["Runtime.enable", "Page.enable", "Runtime.evaluate"].includes(method)) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    checkAbort(this.#signal);
    const id = this.#id++;
    const result = new Promise((resolvePromise, rejectPromise) => {
      const pending = { resolvePromise, rejectPromise, timer: undefined, abort: undefined };
      const cleanup = () => {
        clearTimeout(pending.timer);
        this.#signal?.removeEventListener("abort", pending.abort);
      };
      pending.abort = () => {
        this.#pending.delete(id);
        cleanup();
        rejectPromise(fail("INTERRUPTED"));
      };
      pending.timer = setTimeout(() => {
        this.#pending.delete(id);
        cleanup();
        rejectPromise(fail("DESKTOP_DEBUGGER_UNAVAILABLE"));
      }, this.#deadline === null ? 15_000 : Math.min(15_000, debuggerTimeLeft(this.#deadline)));
      this.#pending.set(id, { ...pending, cleanup });
      this.#signal?.addEventListener("abort", pending.abort, { once: true });
      if (this.#signal?.aborted) pending.abort();
    });
    try { this.#socket.send(JSON.stringify({ id, method, params })); }
    catch {
      const pending = this.#pending.get(id);
      if (pending) {
        pending.cleanup();
        this.#pending.delete(id);
        pending.rejectPromise(fail("DESKTOP_DEBUGGER_UNAVAILABLE"));
      }
    }
    return await result;
  }
  async #message(event) {
    let message;
    try { message = JSON.parse(typeof event.data === "string" ? event.data : String(event.data)); } catch { return; }
    const pending = this.#pending.get(message?.id);
    if (!pending) return;
    pending.cleanup();
    this.#pending.delete(message.id);
    if (message.error !== undefined || message.result === undefined) pending.rejectPromise(fail("DESKTOP_DEBUGGER_UNAVAILABLE"));
    else pending.resolvePromise(message.result);
  }
  #rejectAll() {
    for (const pending of this.#pending.values()) {
      pending.cleanup();
      pending.rejectPromise(fail("DESKTOP_DEBUGGER_UNAVAILABLE"));
    }
    this.#pending.clear();
  }
  close() {
    this.#closed = true;
    this.#rejectAll();
    try { this.#socket.close(); } catch { /* suppressed */ }
  }
}
export function selectControlledAlpha(form) {
  if (!form || typeof form.querySelectorAll !== "function") return false;
  const selects = Array.from(form.querySelectorAll("select"));
  const inputs = Array.from(form.querySelectorAll("input"));
  const textareas = Array.from(form.querySelectorAll("textarea"));
  const setAlpha = (element) => {
    const setter = Object.getOwnPropertyDescriptor(element.constructor.prototype, "value")?.set;
    if (typeof setter !== "function") return false;
    setter.call(element, "alpha");
    element.dispatchEvent(new Event("input", { bubbles: true }));
    element.dispatchEvent(new Event("change", { bubbles: true }));
    return element.value === "alpha";
  };
  if (textareas.length !== 0) return false;
  if (selects.length === 1 && inputs.length === 0) {
    const values = Array.from(selects[0].options, (option) => option.value);
    return !selects[0].disabled && values.length === 3 && values[0] === ""
      && values.includes("alpha") && values.includes("beta") && setAlpha(selects[0]);
  }
  if (selects.length === 0 && inputs.length === 1) {
    const input = inputs[0];
    return input.type === "text" && input.maxLength === 4_000 && !input.disabled && setAlpha(input);
  }
  return false;
}
class FixedDesktopPage {
  #cdp;
  constructor(cdp) { this.#cdp = cdp; }
  async readTestId(testId) {
    if (!Object.values(ID).includes(testId)) throw fail("UI_OPERATION_UNAVAILABLE");
    const observerIds = [ID.app, ID.realtime, ID.remoteTrackCount, ID.conversation, ID.messages, ID.tasks,
      ID.terminalTaskCount, ID.terminalTaskId, ID.terminalTaskStatus, ID.artifactCount,
      ID.artifactRestoreStatus, ID.notificationCount, ID.completedNotificationCount, ID.approvalCount, ID.device, ID.codexTask,
      ID.userInput, ID.approvalStatus, ID.delegateToolAdvertised, ID.delegateTextResponseCount,
      ID.delegateToolResponseCount, ID.delegateSdkCallCount, ID.delegateIpcStartCount, ID.delegateIpcSuccessCount,
      ID.delegateIpcErrorCount, ID.delegateIpcLastErrorCategory, ID.signalr];
    const expression = observerIds.includes(testId)
      ? "(()=>{const id=" + JSON.stringify(testId) +
        ";const roots=[...document.querySelectorAll('.sr-only[aria-hidden=\"true\"]')];" +
        "if(roots.length!==1)return '';const n=[...roots[0].querySelectorAll('[data-testid]')].filter(x=>x.getAttribute('data-testid')===id);" +
        "return n.length===1?(n[0].textContent||''):''})()"
      : "(()=>{const id=" + JSON.stringify(testId) +
        ";const n=[...document.querySelectorAll('[data-testid]')].filter(x=>x.getAttribute('data-testid')===id);" +
        "return n.length===1?(n[0].textContent||''):''})()";
    return normalizeFixedUiValue(testId, await this.#evaluate(expression));
  }
  async clickTestId(testId) {
    if (!Object.values(ACTION).includes(testId)) throw fail("UI_OPERATION_UNAVAILABLE");
    const expression = "(()=>{const id=" + JSON.stringify(testId) +
      ";const n=[...document.querySelectorAll('[data-testid]')].filter(x=>x.getAttribute('data-testid')===id);" +
      "if(n.length!==1||n[0].tagName!=='BUTTON'||n[0].disabled||n[0].getAttribute('aria-busy')==='true')return false;" +
      "n[0].click();return true})()";
    if (await this.#evaluate(expression) !== true) throw fail("UI_OPERATION_UNAVAILABLE");
  }
  async fillFixtureInput(value) {
    if (typeof value !== "string" || value.length < 20 || value.length > 4_000) return false;
    const expression = "(()=>{const n=[...document.querySelectorAll('[data-testid]')].filter(x=>x.getAttribute('data-testid')==='phase9b-fixture-input');" +
      "if(n.length!==1||n[0].tagName!=='INPUT'||n[0].type!=='text'||n[0].disabled)return false;" +
      "const s=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;s.call(n[0]," +
      JSON.stringify(value) + ");n[0].dispatchEvent(new Event('input',{bubbles:true}));" +
      "n[0].dispatchEvent(new Event('change',{bubbles:true}));return n[0].value===" + JSON.stringify(value) + "})()";
    return await this.#evaluate(expression) === true;
  }
  async hasCancelledTask(taskId) {
    if (!UUID.test(taskId ?? "")) throw fail("TASK_ORIGIN_INVALID");
    const expression = `(() => {
      const cards = document.querySelectorAll('[data-testid="phase9b-terminal-task-list"] [data-testid="phase9b-terminal-task"]');
      if (cards.length > 128) return false;
      return Array.from(cards).filter(card =>
        card.querySelector('[data-testid="phase9b-terminal-task-id"]')?.textContent?.toLowerCase() === ${JSON.stringify(taskId.toLowerCase())}
        && card.querySelector('[data-testid="phase9b-terminal-task-status"]')?.textContent === "cancelled"
      ).length === 1;
    })()`;
    return await this.#evaluate(expression) === true;
  }
  async hasPendingInput(identity) {
    return await this.#onPendingInput(identity, "return true;");
  }
  async answerPendingInput(identity, signal) {
    checkAbort(signal);
    if (!await this.#onPendingInput(identity, `return (${selectControlledAlpha.toString()})(button.closest('form'));`)) return false;
    checkAbort(signal);
    return await this.#onPendingInput(identity, "button.click(); return true;");
  }
  async #onPendingInput({ taskId, requestId, requestIdIsString }, action) {
    if (!UUID.test(taskId ?? "") || typeof requestId !== "string" || !requestId.length || requestId.length > 200
        || typeof requestIdIsString !== "boolean") throw fail("USER_INPUT_INVALID");
    const expression = `(() => {
      const buttons = Array.from(document.querySelectorAll('button[data-testid="phase9b-answer-input"]'));
      const matching = buttons.filter(button => {
        const form = button.closest('form');
        return form?.dataset.taskId?.toLowerCase() === ${JSON.stringify(taskId.toLowerCase())}
          && form.dataset.requestId === ${JSON.stringify(requestId)}
          && form.dataset.requestIdIsString === ${JSON.stringify(String(requestIdIsString))};
      });
      if (matching.length !== 1) return false;
      const button = matching[0];
      if (button.disabled || button.getAttribute('aria-busy') === 'true') return false;
      ${action}
    })()`;
    return await this.#evaluate(expression) === true;
  }
  async selectAlpha() {
    const operation = selectControlledAlpha.toString();
    const expression = "(()=>{const n=[...document.querySelectorAll('[data-testid]')].filter(x=>x.getAttribute('data-testid')==='phase9b-answer-input');" +
      "if(n.length!==1||n[0].tagName!=='BUTTON'||n[0].disabled)return false;const f=n[0].closest('form');if(!f)return false;" +
      "return (" + operation + ")(f)})()";
    return await this.#evaluate(expression) === true;
  }
  async pauseSignalR() {
    return normalizeSignalRBridgeValue("pause", await this.#evaluate(
      "(()=>{const b=window.jarvisPhase9b;if(!b||typeof b.pauseSignalR!=='function')return 'unavailable';return b.pauseSignalR()})()"
    ));
  }
  async resumeSignalR() {
    return normalizeSignalRBridgeValue("resume", await this.#evaluate(
      "(()=>{const b=window.jarvisPhase9b;if(!b||typeof b.resumeSignalR!=='function')return 'unavailable';return b.resumeSignalR()})()"
    ));
  }
  async getSignalRState() {
    return normalizeSignalRBridgeValue("state", await this.#evaluate(
      "(()=>{const b=window.jarvisPhase9b;if(!b||typeof b.getSignalRState!=='function')return 'unavailable';return b.getSignalRState()})()"
    ));
  }
  async #evaluate(expression) {
    const response = await this.#cdp.command("Runtime.evaluate", {
      expression, returnByValue: true, awaitPromise: true, userGesture: true
    });
    if (response?.exceptionDetails !== undefined || response?.result?.type === "undefined") throw fail("UI_OPERATION_UNAVAILABLE");
    return response?.result?.value;
  }
  close() { this.#cdp.close(); }
}
export function normalizeSignalRBridgeValue(operation, value) {
  const allowed = operation === "pause" ? ["paused", "disconnected"]
    : operation === "resume" ? ["connected", "disconnected", "paused"]
      : operation === "state" ? ["connecting", "connected", "reconnecting", "disconnected", "paused"] : [];
  if (!allowed.includes(value)) throw fail("UI_OPERATION_UNAVAILABLE");
  return value;
}
function debuggerTimeLeft(deadline) {
  const remaining = Math.floor(deadline - performance.now());
  if (remaining <= 0) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
  return remaining;
}
function transientDebuggerFetchError(error) {
  let cause = error;
  for (let depth = 0; depth < 5 && cause !== null && typeof cause === "object"; depth += 1, cause = cause.cause) {
    if (cause.code === "ECONNREFUSED" || cause.code === "ECONNRESET") return true;
  }
  return false;
}
async function waitForInitialDesktopUi(page, dependencies, deadline, signal) {
  const sleep = dependencies.sleep ?? delay;
  while (true) {
    checkAbort(signal);
    debuggerTimeLeft(deadline);
    const values = await Promise.all([ID.app, ID.realtime, ID.tasks].map((id) => page.readTestId(id)));
    if (values.every((value) => value !== "")) return;
    await sleep(Math.min(100, debuggerTimeLeft(deadline)), signal);
  }
}
export async function connectDesktopDebugger(port, dependencies = {}, signal, expectedUrl) {
  const fetcher = dependencies.fetchImpl ?? globalThis.fetch;
  const Socket = dependencies.WebSocketImpl ?? globalThis.WebSocket;
  if (!Number.isSafeInteger(port) || port < 1 || port > 65535 || typeof expectedUrl !== "string"
      || typeof fetcher !== "function" || typeof Socket !== "function") throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
  const requestedTimeout = dependencies.debuggerTimeoutMs;
  const timeoutMs = Number.isSafeInteger(requestedTimeout) && requestedTimeout > 0
    ? Math.min(requestedTimeout, 10_000) : 10_000;
  const deadline = performance.now() + timeoutMs;
  const sleep = dependencies.sleep ?? delay;
  while (true) {
    checkAbort(signal);
    let response;
    try {
      const timeoutSignal = AbortSignal.timeout(debuggerTimeLeft(deadline));
      const requestSignal = signal ? AbortSignal.any([signal, timeoutSignal]) : timeoutSignal;
      response = await fetcher("http://127.0.0.1:" + String(port) + "/json/list", {
        redirect: "error", signal: requestSignal
      });
    } catch (error) {
      checkAbort(signal);
      if (!transientDebuggerFetchError(error)) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
      await sleep(Math.min(100, debuggerTimeLeft(deadline)), signal);
      continue;
    }
    if (!response?.ok) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    let targets;
    try { targets = await response.json(); } catch { checkAbort(signal); throw fail("DESKTOP_DEBUGGER_UNAVAILABLE"); }
    if (!Array.isArray(targets)) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    if (targets.length === 0) {
      await sleep(Math.min(100, debuggerTimeLeft(deadline)), signal);
      continue;
    }
    if (targets.length !== 1 || !plain(targets[0]) || targets[0].type !== "page") {
      throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    }
    if (typeof targets[0].url !== "string") throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    if (targets[0].url === "" || targets[0].url === "about:blank") {
      await sleep(Math.min(100, debuggerTimeLeft(deadline)), signal);
      continue;
    }
    if (targets[0].url !== expectedUrl) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    const endpoint = targets[0].webSocketDebuggerUrl;
    const endpointPattern = new RegExp("^ws://127\\.0\\.0\\.1:" + port + "/devtools/page/[A-Za-z0-9_-]+$");
    if (typeof endpoint !== "string" || !endpointPattern.test(endpoint)) throw fail("DESKTOP_DEBUGGER_UNAVAILABLE");
    let cdp;
    try { cdp = new CdpConnection(new Socket(endpoint), deadline, signal); }
    catch { throw fail("DESKTOP_DEBUGGER_UNAVAILABLE"); }
    try {
      await cdp.open();
      await cdp.command("Runtime.enable", {});
      await cdp.command("Page.enable", {});
      const page = new FixedDesktopPage(cdp);
      await waitForInitialDesktopUi(page, dependencies, deadline, signal);
      cdp.finishReadiness();
      return page;
    } catch (error) {
      cdp.close();
      throw error;
    }
  }
}
function delay(ms, signal) {
  if (signal?.aborted) return Promise.reject(fail("INTERRUPTED"));
  return new Promise((resolvePromise, rejectPromise) => {
    const timer = setTimeout(() => { signal?.removeEventListener("abort", abort); resolvePromise(); }, ms);
    function abort() { clearTimeout(timer); signal?.removeEventListener("abort", abort); rejectPromise(fail("INTERRUPTED")); }
    signal?.addEventListener("abort", abort, { once: true });
  });
}

const ownFile = fileURLToPath(import.meta.url);
if (process.argv[1] !== undefined && resolve(process.argv[1]) === ownFile) {
  const controller = new AbortController();
  const stop = () => controller.abort();
  process.once("SIGINT", stop);
  process.once("SIGTERM", stop);
  try {
    const result = process.argv.includes("--run-targeted-gaps")
      ? await runTargetedGaps({ signal: controller.signal })
      : await runTargetedI({ signal: controller.signal });
    process.stdout.write(JSON.stringify(result) + "\n");
    process.exitCode = result.status === "PASS" ? 0 : 1;
  } catch {
    process.stdout.write(JSON.stringify(emptyResult("FAIL", "SCENARIO_FAILED",
      process.argv.includes("--run-targeted-gaps"))) + "\n");
    process.exitCode = 1;
  } finally {
    process.removeListener("SIGINT", stop);
    process.removeListener("SIGTERM", stop);
  }
}
