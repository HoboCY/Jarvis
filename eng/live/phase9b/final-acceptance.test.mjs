import test from "node:test";
import assert from "node:assert/strict";
import { createHash, randomUUID } from "node:crypto";
import { chmod, mkdtemp, mkdir, realpath, rm, symlink, utimes, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import desktopPackage from "../../../src/clients/desktop/package.json" with { type: "json" };
import { sha256File } from "../../scripts/release-manifest.mjs";
import {
  FINAL_CONTROLLER_SOURCES,
  allNotificationsSettled,
  assertFrozenCandidate,
  assertDelegationAvailable,
  buildEvidence,
  classifyFinalAcceptance,
  createArtifactBinding,
  createFinalScenarioEvidence,
  createRestorationSnapshot,
  finalAcceptanceGate,
  finalSessionOptions,
  hasCleanInitialDatabaseFacts,
  hasPersistedAssistantReply,
  canDenyFileChange,
  hasOwnedRootWritePolicy,
  isPinnedFileChangeApproval,
  isPersistedUnresumableContinuation,
  manifestContains,
  priorApprovalReplayIsIsolated,
  readFrozenArtifactBinding,
  recoveredTaskInput,
  runApprovalScenario,
  runFinalScenarioFlow,
  sameRestorationSnapshot,
  sameRestoredIds,
  runFinalAcceptance,
  sameArtifactBinding
} from "./final-acceptance.mjs";

import { taskInputPrompt } from "./product-acceptance.mjs";

const candidateSha = "a".repeat(40);
const ids = [
  "isolated-installation", "realtime", "delegated-responses", "restart-cancellation",
  "local-read-task", "user-input", "deny", "approve-once", "device-node-restart", "cold-start"
];
const authEnv = () => ({
  PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED: "1",
  PHASE9B_CODEX_PATH: "/private/tmp/codex",
  PHASE9B_PROVIDER_CONFIG_FILE: "/private/tmp/provider-source.json",
  PHASE9B_FINAL_AUTH_METADATA: "/private/tmp/final-auth-metadata.json",
  PHASE9B_FINAL_ARTIFACT_BINDING: "/private/tmp/final-artifact-binding.json",
  PHASE9B_FINAL_CANDIDATE_SHA: candidateSha,
  PHASE9B_API_PATH: "/private/tmp/api/Jarvis.Api",
  PHASE9B_DEVICE_NODE_PATH: "/private/tmp/device/Jarvis.DeviceNode",
  PHASE9B_DESKTOP_APP_PATH: "/private/tmp/Jarvis.app",
  PHASE9B_SECURITY_REMEDIATION_STATUS: "RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE"
});

test("final gate and final auth reject the targeted-auth contract", () => {
  const env = authEnv();
  assert.equal(finalAcceptanceGate(["--run-final-acceptance"], env), true);
  assert.equal(finalAcceptanceGate(["--run-final-acceptance", "extra"], env), false);
  assert.equal(finalAcceptanceGate(["--run-final-acceptance"], { ...env, PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED: "0" }), false);
  assert.equal(finalSessionOptions(env).useLaunchd, true);
  assert.deepEqual(finalSessionOptions(env).budgetOptions, {
    providerRequests: 12, realtimeConnections: 4, delegationAttempts: 6, codexTasks: 5, retries: 2
  });
  assert.throws(() => finalSessionOptions({ ...env, PHASE9B_TARGETED_AUTH_METADATA: "/private/tmp/targeted.json" }),
    { code: "INVALID_LIVE_CONFIGURATION" });
  assert.throws(() => finalSessionOptions({ ...env, PHASE9B_FINAL_CANDIDATE_SHA: "bad" }),
    { code: "INVALID_LIVE_CONFIGURATION" });
});

test("delegation stops at the ledger limit before submitting another Realtime message", () => {
  const atLimit = fullBudget();
  atLimit.used.delegationAttempts = atLimit.limits.delegationAttempts;
  assert.doesNotThrow(() => assertDelegationAvailable(fullBudget()));
  assert.throws(() => assertDelegationAvailable(atLimit), { code: "BUDGET_EXHAUSTED" });
  assert.throws(() => assertDelegationAvailable(undefined), { code: "VALIDATION_FAILED" });
});

test("the candidate must be clean and match the approved branch and SHA", () => {
  const state = { branch: "codex/phase9b-desktop-golden-path", candidateSha, clean: true };
  assert.doesNotThrow(() => assertFrozenCandidate(state, candidateSha));
  for (const changed of [
    { ...state, clean: false },
    { ...state, candidateSha: "b".repeat(40) },
    { ...state, branch: "main" }
  ]) assert.throws(() => assertFrozenCandidate(changed, candidateSha), { code: "INVALID_LIVE_CONFIGURATION" });
});

test("a missing or stopped A-J matrix cannot pass; the observed Path C case stays partial", () => {
  const budget = fullBudget();
  const complete = ids.map((id) => ({ id, status: "PASS", observed: true }));
  assert.equal(classifyFinalAcceptance({
    scenarios: complete, cleanupPassed: true, bindingPassed: true, budget
  }).status, "PASS");
  const missing = classifyFinalAcceptance({
    scenarios: complete.slice(0, -1), cleanupPassed: true, bindingPassed: true, budget
  });
  assert.equal(missing.status, "LIVE_PARTIAL");
  assert.equal(missing.executionStatus, "STOPPED");
  assert.equal(classifyFinalAcceptance({
    scenarios: complete, cleanupPassed: true, bindingPassed: true,
    budget: { limits: fullBudget().limits, used: { providerRequests: 0 } }
  }).status, "LIVE_PARTIAL");
  assert.equal(classifyFinalAcceptance({
    scenarios: [...complete, complete[0]], cleanupPassed: true, bindingPassed: true, budget
  }).status, "LIVE_PARTIAL");
  const pathC = complete.map((scenario) => scenario.id === "device-node-restart"
    ? { ...scenario, status: "BLOCKED" } : scenario);
  const partial = classifyFinalAcceptance({
    scenarios: pathC, cleanupPassed: true, bindingPassed: true, budget
  });
  assert.equal(partial.status, "LIVE_PARTIAL");
  assert.equal(partial.executionStatus, "COMPLETE");
});

test("cleanup, binding, or budget failures prevent final PASS", () => {
  const scenarios = ids.map((id) => ({ id, status: "PASS", observed: true }));
  assert.equal(classifyFinalAcceptance({
    scenarios, cleanupPassed: false, bindingPassed: true, budget: fullBudget()
  }).status, "LIVE_PARTIAL");
  assert.equal(classifyFinalAcceptance({
    scenarios, cleanupPassed: true, bindingPassed: false, budget: fullBudget()
  }).status, "LIVE_PARTIAL");
  assert.equal(classifyFinalAcceptance({
    scenarios, cleanupPassed: true, bindingPassed: true, budget: fullBudget({ retries: 3 })
  }).status, "LIVE_BUDGET_EXHAUSTED");
  assert.equal(classifyFinalAcceptance({
    scenarios, cleanupPassed: true, bindingPassed: true, budget: fullBudget(), budgetFailure: true
  }).status, "LIVE_BUDGET_EXHAUSTED");
  assert.equal(classifyFinalAcceptance({
    scenarios, cleanupPassed: true, bindingPassed: true, budget: null
  }).status, "LIVE_PARTIAL");
});

test("A rejects any persisted global message progress before connecting Desktop", async (t) => {
  const fixture = await makeScenarioFlowFixture(t, { messageProgress: { count: 0, maxSequence: 4 } });
  const results = [];
  assert.equal(hasCleanInitialDatabaseFacts({
    tasks: [], conversationCount: 1, messageProgress: { count: 0, maxSequence: 0 }
  }), true);
  for (const messageProgress of [
    { count: 1, maxSequence: 1 },
    { count: 0, maxSequence: 1 },
    { count: -1, maxSequence: 0 },
    { count: 0, maxSequence: Number.MAX_SAFE_INTEGER + 1 },
    undefined
  ]) {
    assert.equal(hasCleanInitialDatabaseFacts({ tasks: [], conversationCount: 1, messageProgress }), false);
  }
  await assert.rejects(runFinalScenarioFlow(fixture.flowArgs(results)), { code: "PREEXISTING_TASK" });
  assert.equal(fixture.connectCount(), 0);
  assert.deepEqual(results, []);
});

test("A waits for the desktop to finish connecting and accepts the real database health projection", async (t) => {
  const fixture = await makeScenarioFlowFixture(t, { realtimeStatuses: ["connected", "error"] });
  const results = [];
  const args = fixture.flowArgs(results);
  const attach = args.dependencies.connectDesktop;
  let appReads = 0;
  args.dependencies.connectDesktop = async (...values) => {
    const page = await attach(...values);
    const read = page.readTestId.bind(page);
    page.readTestId = async (id) => id === "phase9b-app-status" && appReads++ === 0 ? "starting" : await read(id);
    return page;
  };
  await assert.rejects(runFinalScenarioFlow(args), { code: "REALTIME_UNAVAILABLE" });
  assert.ok(appReads >= 2);
  assert.equal(results[0].status, "PASS");
});

test("B waits while connecting, clicks only disconnected once, and fails fast on error or unknown state", async (t) => {
  for (const testCase of [
    { statuses: ["connected", "connected", "error"], expectedClicks: [], expectedReads: 3 },
    { statuses: ["connected", "connecting", "error"], expectedClicks: [], expectedReads: 3 },
    { statuses: ["connected", "disconnected", "error"], expectedClicks: ["phase9b-connect-realtime"], expectedReads: 3 },
    { statuses: ["connected", "error"], expectedClicks: [], expectedReads: 2 },
    { statuses: ["connected", "future-state"], expectedClicks: [], expectedReads: 2 }
  ]) {
    const fixture = await makeScenarioFlowFixture(t, { realtimeStatuses: testCase.statuses });
    const results = [];
    await assert.rejects(runFinalScenarioFlow(fixture.flowArgs(results)), { code: "REALTIME_UNAVAILABLE" });
    assert.deepEqual(fixture.clicks, testCase.expectedClicks);
    assert.equal(fixture.realtimeReads(), testCase.expectedReads);
    assert.deepEqual(results.map(({ id, status, errorCategory }) => ({ id, status, errorCategory })), [
      { id: "isolated-installation", status: "PASS", errorCategory: undefined },
      { id: "realtime", status: "FAIL", errorCategory: "REALTIME_UNAVAILABLE" }
    ]);
  }
});

test("J restores the same task and notification UUIDs from SQLite regardless of hex case or row order", () => {
  const expected = [uuid(201), uuid(202)];
  const restored = expected.map((id) => id.toUpperCase()).reverse();
  assert.equal(sameRestoredIds(expected, restored), true);
  assert.equal(sameRestoredIds(expected, [restored[0], uuid(203)]), false);
  assert.equal(sameRestoredIds(expected, [restored[0], restored[0]]), false);
  assert.equal(sameRestoredIds([expected[0], expected[0].toUpperCase()], expected), false);
  assert.equal(sameRestoredIds(expected, restored.slice(1)), false);
});

test("J continuity requires a persisted assistant reply in the restored session at a new sequence", () => {
  const conversationId = uuid(201);
  const sessionId = uuid(202);
  const facts = { normalizedMessages: [
    { Role: 0, Status: 2, RealtimeSessionId: sessionId, Sequence: 20 },
    { Role: 1, Status: 2, RealtimeSessionId: sessionId, Sequence: 21 }
  ] };
  assert.equal(hasPersistedAssistantReply(facts, conversationId, sessionId, 20), true);
  assert.equal(hasPersistedAssistantReply({ normalizedMessages: [facts.normalizedMessages[0]] }, conversationId, sessionId, 20), false);
  assert.equal(hasPersistedAssistantReply({ normalizedMessages: [{
    ...facts.normalizedMessages[1], RealtimeSessionId: uuid(203)
  }] }, conversationId, sessionId, 20), false);
  assert.equal(hasPersistedAssistantReply({ normalizedMessages: [{
    ...facts.normalizedMessages[1], Sequence: 20
  }] }, conversationId, sessionId, 20), false);
});

test("G recognizes a pinned file change for denial and requires a single owned-root policy", () => {
  const root = "/private/tmp/phase9b-owned-root";
  const approval = {
    itemId: "item-fixed", startedAtMs: 1, threadId: "thread-fixed", turnId: "turn-fixed",
    grantRoot: root, reason: "controlled fixture"
  };
  assert.equal(isPinnedFileChangeApproval(JSON.stringify(approval)), true);
  assert.equal(isPinnedFileChangeApproval(JSON.stringify({ ...approval, requestedActionTargets: [root] })), false);
  assert.equal(isPinnedFileChangeApproval(JSON.stringify({ ...approval, startedAtMs: -1 })), false);
  assert.equal(isPinnedFileChangeApproval(JSON.stringify({ ...approval, grantRoot: undefined })), true);
  assert.equal(isPinnedFileChangeApproval(JSON.stringify({ ...approval, grantRoot: `${root}/..` })), true);
  assert.equal(canDenyFileChange(JSON.stringify(approval), root), true);
  assert.equal(canDenyFileChange(JSON.stringify({ ...approval, grantRoot: undefined }), root), true);
  assert.equal(canDenyFileChange(JSON.stringify({ ...approval, grantRoot: `${root}/..` }), root), false);

  const policy = { ReadFiles: true, WriteFiles: true, AllowedRoots: [root], RunCommands: false, Network: false };
  assert.equal(hasOwnedRootWritePolicy(JSON.stringify(policy), root), true);
  assert.equal(hasOwnedRootWritePolicy(JSON.stringify({ ...policy, AllowedRoots: [root, "/private/tmp"] }), root), false);
  assert.equal(hasOwnedRootWritePolicy(JSON.stringify({ ...policy, RunCommands: true }), root), false);
  assert.equal(hasOwnedRootWritePolicy(JSON.stringify({ ...policy, Network: true }), root), false);
  assert.equal(hasOwnedRootWritePolicy(JSON.stringify({ ...policy, Extra: false }), root), false);
});

test("G denies the unique pending file-write request and verifies the original execution failed on denial", async (t) => {
  const root = await realpath(await mkdtemp(join(tmpdir(), "phase9b-deny-")));
  t.after(() => rm(root, { recursive: true, force: true }));
  const target = join(root, "denied.txt");
  const native = { itemId: "item-1", threadId: "thread-1", turnId: "turn-1", startedAtMs: 1 };
  const permission = (fileSystem, network = null) => ({ ...native, cwd: root, permissions: { fileSystem, network } });
  const entry = { access: "write", path: { type: "path", path: target } };
  const write = permission({ write: [target] });
  for (const example of [
    { name: "no grant requested" },
    { name: "null grant", grantRoot: null },
    { name: "owned root", grantRoot: root },
    { name: "different grant", grantRoot: `${root}/..`, rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "native single-file write permission", kind: 2, request: write },
    { name: "native single write entry", kind: 2, request: permission({ entries: [entry] }) },
    { name: "equivalent pinned path representations", kind: 2,
      request: permission({ entries: [entry], write: [target], read: [], globScanMaxDepth: null }, { enabled: false }) },
    { name: "additional file", kind: 2, request: permission({ write: [target, join(root, "extra")] }), rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "parent directory", kind: 2, request: permission({ write: [root] }), rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "different entry and legacy write paths", kind: 2,
      request: permission({ write: [target], entries: [{ ...entry, path: { type: "path", path: root } }] }), rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "additional read", kind: 2, request: permission({ write: [target], read: [root] }), rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "network access", kind: 2, request: permission({ write: [target] }, { enabled: true }), rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "unknown permission", kind: 2, request: { ...write, permissions: { ...write.permissions, shell: true } }, rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "empty permission", kind: 2, request: permission({ entries: [] }), rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "different turn", kind: 2, request: { ...write, turnId: "other-turn" }, rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "different cwd", kind: 2, request: { ...write, cwd: dirname(root) }, rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "command request", kind: 0, request: write, rejected: "APPROVAL_REQUEST_MISMATCH" },
    { name: "approve once requires the native isolation check", kind: 2, request: write, decision: "approve", rejected: "SCENARIO_DRIVER_UNAVAILABLE" },
    { name: "scope already set", pendingScope: 0, grantRoot: root, beforeClick: true },
    { name: "different pending execution", wrongExecution: true, grantRoot: root, beforeClick: true },
    { name: "different terminal reason", errorCode: "approval_expired", afterClick: true },
    { name: "different resolved approval", wrongApproval: true, afterClick: true }
  ]) await t.test(example.name, async () => {
    const task = { Id: uuid(31), WorkerKind: 2, Status: 3, CapabilityEnvelopeJson: JSON.stringify({
      readFiles: true, writeFiles: true, runCommands: false, network: false, allowedRoots: [root]
    }) };
    const execution = { Id: uuid(32), TaskId: task.Id, Status: 2, CodexThreadId: native.threadId, CodexTurnId: native.turnId };
    const approval = { Id: uuid(33), TaskId: task.Id, ExecutionId: example.wrongExecution ? uuid(34) : execution.Id,
      Kind: example.kind ?? 1, Status: 0, Scope: example.pendingScope ?? null,
      RequestedActionJson: JSON.stringify(example.request ?? { ...native, grantRoot: example.grantRoot }) };
    const facts = { tasks: [task], executions: [execution], approvals: [approval] };
    const clicks = [];
    const context = {
      decision: example.decision ?? "deny", allowedRoot: root, path: target, expectedText: "test",
      beforeTaskIds: async () => new Set(), delegate: async () => {}, getFacts: async () => ({ tasks: [task] }),
      currentTaskFacts: async () => facts, page: { clickTestId() {} }, action: { deny: "deny" },
      id: { approvalStatus: "status", approvalCount: "count" }, readUi: async () => ({ status: "pending", count: 1 }),
      poll: async (read, ready) => { const value = await read(); assert.ok(ready(value)); return value; },
      click: async (action) => {
        clicks.push(action);
        approval.Status = 2;
        approval.Scope = 0;
        if (example.wrongApproval) facts.approvals = [{ ...approval, Id: uuid(35) }];
        task.Status = 8;
        task.ErrorCode = example.errorCode ?? "approval_denied";
        execution.Status = 5;
      }
    };
    const run = () => runApprovalScenario({ context, expectedStatus: 2 });
    if (example.rejected || example.beforeClick || example.afterClick) {
      await assert.rejects(run, { code: example.rejected ?? (example.beforeClick ? "TASK_ORIGIN_INVALID" : "VALIDATION_FAILED") });
    } else {
      const result = await run();
      assert.equal(result.approvalId, approval.Id);
      assert.equal(result.executionId, execution.Id);
    }
    assert.deepEqual(clicks, example.rejected || example.beforeClick ? [] : ["deny"]);
  });
});

test("H approves only the specified native write after verifying isolation, then replays the same decision", async (t) => {
  const root = await realpath(await mkdtemp(join(tmpdir(), "phase9b-approve-")));
  t.after(() => rm(root, { recursive: true, force: true }));
  const path = join(root, "approved.txt");
  const nonce = randomUUID();
  const fixture = join(root, "phase9b-nonce-fixture.json");
  const original = JSON.stringify({ schemaVersion: 1, nonce });
  await writeFile(fixture, original, { mode: 0o600 });
  const expectedBytes = Buffer.from(nonce + "\n");
  const digest = (bytes) => createHash("sha256").update(bytes).digest("hex");
  const task = { Id: uuid(41), WorkerKind: 2, Status: 3, CapabilityEnvelopeJson: JSON.stringify({
    readFiles: true, writeFiles: true, runCommands: false, network: false, allowedRoots: [root]
  }) };
  const execution = { Id: uuid(42), Status: 2, CodexThreadId: "thread-1", CodexTurnId: "turn-1" };
  const request = { itemId: "item-1", threadId: execution.CodexThreadId, turnId: execution.CodexTurnId,
    cwd: root, startedAtMs: 1, permissions: { fileSystem: { write: [path] } } };
  const approval = { Id: uuid(43).toUpperCase(), TaskId: task.Id, ExecutionId: execution.Id, Kind: 2, Scope: null, Status: 0,
    RequestedActionJson: JSON.stringify(request) };
  const facts = { tasks: [task], executions: [execution], approvals: [approval] };
  const decisions = [];
  let artifactVisible = false;
  const context = {
    decision: "approve", allowedRoot: root, path, expectedText: expectedBytes.toString(), expectedBytes,
    nonceFixturePath: fixture, nonceFixture: { sha256: digest(original) },
    verifyNativeWriteIsolation: async () => true,
    beforeTaskIds: async () => new Set(), getFacts: async () => ({ tasks: [task] }), currentTaskFacts: async () => facts,
    delegate: async (prompt) => assert.match(prompt, /^\/task /), page: { clickTestId() {} }, action: { approve: "approve" },
    id: { approvalStatus: "status", approvalCount: "count", artifactCount: "files", artifactSha256: "hash" },
    readUi: async (ids) => {
      if (ids.includes("hash")) assert.ok(artifactVisible, "the renderer has not mounted the artifact hash yet");
      const state = { status: "pending", count: 1, files: Number(artifactVisible), hash: digest(expectedBytes) };
      if (ids.includes("files")) artifactVisible = true;
      return Object.fromEntries(ids.map((id) => [id, state[id]]));
    },
    poll: async (read, ready) => {
      const first = await read();
      if (ready(first)) return first;
      const next = await read();
      assert.ok(ready(next));
      return next;
    },
    click: async (action) => {
      decisions.push(action);
      await writeFile(path, expectedBytes, { flag: "wx" });
      approval.Status = 1;
      approval.Scope = 0;
      task.Status = 7;
      execution.Status = 4;
      execution.ArtifactManifestJson = JSON.stringify([{ path, size: expectedBytes.length, sha256: digest(expectedBytes) }]);
    },
    session: { isolation: { localBearer: "test-local", port: 1234 } },
    dependencies: { fetchImpl: async (_url, init) => {
      const desktopRequestId = `approval-decision:${uuid(43)}:approve:once`;
      assert.equal(init.headers["Idempotency-Key"], desktopRequestId);
      assert.equal(JSON.parse(init.body).clientRequestId, desktopRequestId);
      decisions.push("replay");
      return { ok: true, status: 200, json: async () => ({ id: approval.Id, status: "approved", scope: "once" }) };
    } }
  };
  const run = (overrides = {}) => runApprovalScenario({ context: { ...context, ...overrides }, expectedStatus: 1 });
  await assert.rejects(() => run({ verifyNativeWriteIsolation: async () => false }), { code: "SCENARIO_DRIVER_UNAVAILABLE" });
  approval.Kind = 1;
  approval.RequestedActionJson = JSON.stringify({ itemId: "item-1", threadId: execution.CodexThreadId,
    turnId: execution.CodexTurnId, startedAtMs: 1, grantRoot: root });
  await assert.rejects(() => run(), { code: "SCENARIO_DRIVER_UNAVAILABLE" });
  approval.Kind = 2;
  approval.RequestedActionJson = JSON.stringify({ ...request, permissions: { fileSystem: { write: [root] } } });
  await assert.rejects(() => run(), { code: "SCENARIO_DRIVER_UNAVAILABLE" });
  assert.deepEqual(decisions, []);
  approval.RequestedActionJson = JSON.stringify(request);
  const result = await run();
  assert.equal(result.artifactHash, digest(expectedBytes));
  assert.deepEqual(decisions, ["approve", "replay"]);
});

test("H waits for the pending approval UI and notification delivery before running onPending replay checks", async (t) => {
  const root = await realpath(await mkdtemp(join(tmpdir(), "phase9b-pending-settle-")));
  t.after(() => rm(root, { recursive: true, force: true }));
  const path = join(root, "cross-request.txt");
  const task = { Id: uuid(51), WorkerKind: 2, Status: 3, CapabilityEnvelopeJson: JSON.stringify({
    readFiles: true, writeFiles: true, runCommands: false, network: false, allowedRoots: [root]
  }) };
  const execution = { Id: uuid(52), Status: 2, CodexThreadId: "thread-2", CodexTurnId: "turn-2" };
  const approval = { Id: uuid(53), TaskId: task.Id, ExecutionId: execution.Id, Kind: 2, Scope: null, Status: 0,
    RequestedActionJson: JSON.stringify({
      itemId: "item-2", threadId: execution.CodexThreadId, turnId: execution.CodexTurnId,
      cwd: root, startedAtMs: 1, permissions: { fileSystem: { write: [path] } }
    }) };
  const notification = { Id: uuid(54), TaskId: task.Id, Type: "approval.requested", Status: 0, ApprovalId: approval.Id };
  let uiPending = false;
  let uiReads = 0;
  let factReadsAfterUi = 0;
  const order = [];
  const context = {
    decision: "deny", allowedRoot: root, path, expectedText: "cross-request\n",
    beforeTaskIds: async () => new Set(),
    getFacts: async () => {
      if (uiPending) {
        factReadsAfterUi += 1;
        if (factReadsAfterUi >= 2 && notification.Status === 0) {
          notification.Status = 1;
          order.push("notification-delivered");
        }
      }
      return { tasks: [task], notifications: [{ ...notification }] };
    },
    currentTaskFacts: async () => ({
      tasks: [{ ...task }], executions: [{ ...execution }], approvals: [{ ...approval }],
      notifications: [{ ...notification }]
    }),
    delegate: async () => {},
    page: { clickTestId() {} },
    action: { deny: "deny" },
    id: { approvalStatus: "status", approvalCount: "count" },
    readUi: async (ids) => {
      uiReads += 1;
      if (uiReads >= 2 && !uiPending) {
        uiPending = true;
        order.push("ui-pending");
      }
      const state = { status: uiPending ? "pending" : "idle", count: uiPending ? 1 : 0 };
      return Object.fromEntries(ids.map((item) => [item, state[item]]));
    },
    poll: async (read, ready) => {
      for (let i = 0; i < 10; i++) {
        const value = await read();
        if (ready(value)) return value;
      }
      throw Object.assign(new Error("timeout"), { code: "TIMEOUT" });
    },
    sleep: async () => {},
    onPending: async () => {
      order.push("on-pending");
      assert.equal(uiPending, true, "desktop UI must show the pending approval before replay isolation runs");
      assert.equal(notification.Status, 1, "approval.requested notification must be delivered before beforeSnapshot");
    },
    click: async (actionName) => {
      assert.equal(actionName, "deny");
      order.push("deny-clicked");
      approval.Status = 2;
      approval.Scope = 0;
      task.Status = 8;
      task.ErrorCode = "approval_denied";
      execution.Status = 5;
    }
  };
  const result = await runApprovalScenario({ context, expectedStatus: 2 });
  assert.equal(result.approvalId, approval.Id);
  assert.deepEqual(order, ["ui-pending", "notification-delivered", "on-pending", "deny-clicked"]);
  assert.equal(allNotificationsSettled({ notifications: [{ Status: 0 }] }), false);
  assert.equal(allNotificationsSettled({ notifications: [{ Status: 1 }, { Status: 2 }] }), true);
  assert.equal(allNotificationsSettled({ notifications: [] }), true);
});

test("the prompt modes never disclose the fixture nonce", () => {
  const nonce = "123e4567-e89b-42d3-a456-426614174099";
  const fixturePath = "/private/tmp/phase9b-nonce-fixture.json";
  for (const mode of ["cancel", "resume"]) {
    const prompt = taskInputPrompt(fixturePath, "/private/tmp", uuid(12), "a".repeat(64), mode);
    assert.match(prompt, /^\/task /);
    const args = JSON.parse(prompt.split("delegate_task arguments: ")[1]);
    assert.deepEqual(args.sourceMessageIds, [uuid(12)]);
    assert.deepEqual(args.capabilityEnvelope, { readFiles: true, writeFiles: false, runCommands: false, network: false, allowedRoots: ["/private/tmp"] });
    assert.equal(args.attachmentRefs.length, mode === "resume" ? 1 : 0);
    assert.equal(prompt.includes("#sha256=" + "a".repeat(64)), mode === "resume");
    assert.equal(prompt.includes(nonce), false);
    assert.equal(prompt.includes(fixturePath), mode === "resume");
  }
  assert.throws(() => taskInputPrompt(fixturePath, "/private/tmp", uuid(12), "a".repeat(64), nonce), { code: "INVALID_LIVE_CONFIGURATION" });
});

test("J snapshot rejects same-count approval changes and same-basename artifact substitution", async (t) => {
  const root = await realpath(await mkdtemp(join(tmpdir(), "phase9b-final-snapshot-")));
  t.after(async () => await rm(root, { recursive: true, force: true }));
  const firstPath = join(root, "approved", "result.txt");
  const replacementPath = join(root, "replacement", "result.txt");
  await mkdir(join(root, "approved"), { recursive: true });
  await mkdir(join(root, "replacement"), { recursive: true });
  const artifactBytes = Buffer.from("same bytes\n", "utf8");
  const artifactHash = createHash("sha256").update(artifactBytes).digest("hex");
  await writeFile(firstPath, artifactBytes);
  await writeFile(replacementPath, artifactBytes);
  const source = { taskId: uuid(1), executionId: uuid(2), approvalId: uuid(3) };
  const target = { taskId: uuid(4), executionId: uuid(5), approvalId: uuid(6) };
  const facts = [
    restorationFacts(source, firstPath, artifactHash.toUpperCase(), artifactBytes.length, 1),
    restorationFacts(target, null, null, 0, 0)
  ];
  const before = await createRestorationSnapshot(facts, { allowedRoot: root });
  const unchanged = await createRestorationSnapshot(structuredClone(facts), { allowedRoot: root });
  const tree = { entries: [{ path: "approved/result.txt", type: "file", size: artifactBytes.length, sha256: artifactHash }] };
  assert.equal(priorApprovalReplayIsIsolated({
    replayStatus: 200, beforeSnapshot: before, afterSnapshot: unchanged,
    beforeTree: tree, afterTree: tree, source, target
  }), true);

  const changedApproval = structuredClone(facts);
  changedApproval[1].approvals[0].Status = 1;
  changedApproval[1].approvals[0].Scope = 0;
  const changedState = await createRestorationSnapshot(changedApproval, { allowedRoot: root });
  assert.equal(sameRestorationSnapshot(before, changedState), false);
  const invalidPending = structuredClone(facts);
  invalidPending[1].approvals[0].Scope = 0;
  await assert.rejects(createRestorationSnapshot(invalidPending, { allowedRoot: root }), { code: "VALIDATION_FAILED" });
  assert.equal(priorApprovalReplayIsIsolated({
    replayStatus: 200, beforeSnapshot: before, afterSnapshot: changedState,
    beforeTree: tree, afterTree: tree, source, target
  }), false);

  const substitutedArtifact = structuredClone(facts);
  substitutedArtifact[0].executions[0].ArtifactManifestJson = JSON.stringify([{
    Path: replacementPath, Size: artifactBytes.length, Sha256: artifactHash
  }]);
  const replaced = await createRestorationSnapshot(substitutedArtifact, { allowedRoot: root });
  assert.equal(sameRestorationSnapshot(before, replaced), false);
  assert.equal(manifestContains(JSON.stringify([{
    Path: replacementPath, Size: artifactBytes.length, Sha256: artifactHash
  }]), firstPath, artifactHash, artifactBytes.length), false);
  assert.equal(priorApprovalReplayIsIsolated({
    replayStatus: 200, beforeSnapshot: before, afterSnapshot: replaced,
    beforeTree: tree, afterTree: tree, source, target
  }), false);
  assert.equal(priorApprovalReplayIsIsolated({
    replayStatus: 409, beforeSnapshot: before, afterSnapshot: unchanged,
    beforeTree: tree, afterTree: tree, source, target
  }), false);
});

test("cleanup failures remain in evidence even if every A-J scenario passed", () => {
  const startedAtUtc = "2026-09-27T00:00:00.000Z";
  const finishedAtUtc = "2026-09-27T00:01:00.000Z";
  const scenarios = ids.map((id) => createFinalScenarioEvidence(id, {
    observed: true, status: "PASS", counts: { taskCount: 1 }
  }, new Date(startedAtUtc)));
  const evidence = buildEvidence({
    runId: randomUUID(), baselineSha: "b".repeat(40), candidateSha,
    startedAtUtc, finishedAtUtc, status: "LIVE_PARTIAL", executionStatus: "COMPLETE",
    scenarios, budgets: fullBudget(), controllerFailureCode: "CLEANUP_FAILED"
  });
  assert.equal(evidence.executionStatus, "COMPLETE");
  assert.equal(evidence.provider.electronVersion, desktopPackage.devDependencies.electron);
  assert.deepEqual(evidence.errors, [{ category: "CLEANUP_FAILED" }]);
  assert.equal(Object.hasOwn(evidence.scenarios[0], "counts"), false);
  const cleanupAndBindingFailure = buildEvidence({
    runId: randomUUID(), baselineSha: "b".repeat(40), candidateSha,
    startedAtUtc, finishedAtUtc, status: "LIVE_PARTIAL", executionStatus: "COMPLETE",
    scenarios, budgets: fullBudget(), controllerFailureCodes: ["CLEANUP_FAILED", "VALIDATION_FAILED"]
  });
  assert.deepEqual(cleanupAndBindingFailure.errors, [
    { category: "CLEANUP_FAILED" }, { category: "VALIDATION_FAILED" }
  ]);
});

test("stopped evidence retains scenario statuses and maps internal errors into the evidence schema", () => {
  const now = new Date();
  const scenarios = ids.map((id, index) => index === 0
    ? createFinalScenarioEvidence(id, { observed: true, status: "FAIL", errorCategory: "SERVICE_UNREADY" }, now)
    : { id, status: "UNVERIFIED", startedAtUtc: now.toISOString(), finishedAtUtc: now.toISOString(),
        durationMs: 0, errorCategory: "SERVICE_UNREADY", observed: false });
  const evidence = buildEvidence({
    runId: randomUUID(), baselineSha: "b".repeat(40), candidateSha, startedAtUtc: now.toISOString(),
    finishedAtUtc: now.toISOString(), status: "LIVE_PARTIAL", executionStatus: "STOPPED",
    scenarios, budgets: fullBudget(), controllerFailureCode: "SERVICE_UNREADY"
  });
  assert.equal(evidence.scenarios[0].status, "FAIL");
  assert.ok(evidence.scenarios.slice(1).every((s) => s.status === "UNVERIFIED"));
  assert.ok(evidence.scenarios.every((s) => s.errorCategory === "PROCESS_ERROR"));
  assert.deepEqual(evidence.errors, [{ category: "PROCESS_ERROR" }]);
});

test("I checks a post-restart heartbeat from the original executor before the desktop input", async () => {
  const identity = { taskId: uuid(1), executionId: uuid(2), deviceId: uuid(3), inputId: uuid(4),
    threadId: "thread-fixed", turnId: "turn-fixed", requestId: "3", requestIdIsString: false };
  const execution = { Id: identity.executionId, DeviceId: identity.deviceId, DeviceStatus: 0,
    DeviceLastSeenAtMs: 101, CodexThreadId: identity.threadId, CodexTurnId: identity.turnId };
  const facts = { tasks: [{ Id: identity.taskId }], executions: [execution], inputs: [{
    Id: identity.inputId, RequestId: identity.requestId, RequestIdIsString: 0, Status: 0
  }], events: [], notifications: [] };
  let displayed = true;
  let reads = 0;
  const page = { async hasPendingInput(expected) {
    assert.deepEqual(expected, identity);
    reads += 1;
    return displayed;
  } };
  for (const other of [
    { DeviceId: uuid(5) }, { DeviceStatus: 1 }, { DeviceLastSeenAtMs: 100 }, { DeviceLastSeenAtMs: null }
  ]) assert.equal(await recoveredTaskInput({ ...facts, executions: [{ ...execution, ...other }] }, identity, 100, page), null);
  assert.equal(reads, 0);
  assert.equal(await recoveredTaskInput(facts, identity, 100, page), "pending");
  displayed = false;
  assert.equal(await recoveredTaskInput(facts, identity, 100, page), null);
  assert.equal(reads, 2);
});

test("I is BLOCKED only for the persisted fail-closed continuation outcome", async () => {
  const identity = {
    taskId: "123e4567-e89b-42d3-a456-426614174001",
    executionId: "123e4567-e89b-42d3-a456-426614174002",
    inputId: "123e4567-e89b-42d3-a456-426614174003",
    requestId: "request-fixed",
    requestIdIsString: true,
    deviceId: uuid(21),
    threadId: "thread-fixed",
    turnId: "turn-fixed"
  };
  const facts = {
    tasks: [{ Id: identity.taskId, Status: 8 }],
    executions: [{ Id: identity.executionId, CodexThreadId: identity.threadId, CodexTurnId: identity.turnId, Status: 5,
      DeviceId: identity.deviceId, DeviceStatus: 0, DeviceLastSeenAtMs: 101 }],
    inputs: [{ Id: identity.inputId, TaskId: identity.taskId, ExecutionId: identity.executionId,
      RequestId: identity.requestId, RequestIdIsString: 1, ThreadId: identity.threadId, TurnId: identity.turnId, Status: 2 }],
    events: [{ EventType: "task.failed" }],
    notifications: [
      { Type: "task.needsUserInput", Status: 3 },
      { Type: "task.failed", Status: 0 }
    ]
  };
  assert.equal(isPersistedUnresumableContinuation(facts, identity), true);
  assert.equal(await recoveredTaskInput(facts, identity, 100, { readTestId: async () => "ready" }), "unsupported");
  assert.equal(await recoveredTaskInput(facts, identity, 100, { readTestId: async () => "pending" }), null);
  assert.equal(await recoveredTaskInput(facts, identity, 101, {}), null);
  assert.equal(isPersistedUnresumableContinuation({
    ...facts, inputs: [{ ...facts.inputs[0], Status: 0 }]
  }, identity), false);
  assert.equal(isPersistedUnresumableContinuation({
    ...facts, notifications: [{ Type: "task.needsUserInput", Status: 0 }, facts.notifications[1]]
  }, identity), false);
  assert.equal(isPersistedUnresumableContinuation(facts, { ...identity, taskId: "123e4567-e89b-42d3-a456-426614174099" }), false);
  for (const [key, value] of [
    ["Id", "123e4567-e89b-42d3-a456-426614174099"],
    ["TaskId", "123e4567-e89b-42d3-a456-426614174099"],
    ["ExecutionId", "123e4567-e89b-42d3-a456-426614174099"],
    ["RequestId", "request-other"],
    ["ThreadId", "thread-other"],
    ["TurnId", "turn-other"]
  ]) {
    assert.equal(isPersistedUnresumableContinuation({
      ...facts, inputs: [{ ...facts.inputs[0], [key]: value }]
    }, identity), false, `input ${key} must remain bound to the original identity`);
  }
  const blocked = createFinalScenarioEvidence("device-node-restart", {
    observed: true, status: "BLOCKED", errorCategory: "CODEX_PENDING_INTERACTION_NOT_RESUMABLE"
  });
  assert.equal(blocked.errorCategory, "CODEX_PENDING_INTERACTION_NOT_RESUMABLE");
  const blockedEvidence = buildEvidence({
    runId: randomUUID(), baselineSha: "b".repeat(40), candidateSha,
    startedAtUtc: "2026-09-27T00:00:00.000Z", finishedAtUtc: "2026-09-27T00:01:00.000Z",
    status: "LIVE_PARTIAL", executionStatus: "COMPLETE",
    scenarios: [...ids.filter((id) => id !== "device-node-restart").map((id) => createFinalScenarioEvidence(id, {
      observed: true, status: "PASS"
    })), blocked], budgets: fullBudget()
  });
  assert.ok(blockedEvidence.errors.some((error) => error.category === "CODEX_PENDING_INTERACTION_NOT_RESUMABLE"));
});

test("a mismatched frozen binding stops before a session can start", async () => {
  let sessionCreates = 0;
  const frozen = { schemaVersion: 1, candidateSha, entries: [], fingerprint: "c".repeat(64) };
  const result = await runFinalAcceptance({
    argv: ["--run-final-acceptance"],
    env: authEnv(),
    repositoryRoot: "/private/tmp/jarvis-final-controller",
    dependencies: {
      readCandidateState: async () => ({ branch: "codex/phase9b-desktop-golden-path", candidateSha, clean: true }),
      readFrozenArtifactBinding: async () => frozen,
      createArtifactBinding: async () => ({ ...frozen, fingerprint: "d".repeat(64) }),
      readBaselineSha: async () => "b".repeat(40),
      createSession: () => { sessionCreates += 1; throw new Error("must not start"); }
    }
  });
  assert.equal(result.status, "LIVE_PARTIAL");
  assert.equal(result.executionStatus, "STOPPED");
  assert.equal(result.failureCode, "VALIDATION_FAILED");
  assert.equal(result.evidenceWritten, false);
  assert.equal(sessionCreates, 0);
});

test("an abort at prepare drains once and an invalid final budget never writes evidence", async () => {
  const controller = new AbortController();
  const frozen = { schemaVersion: 1, candidateSha, entries: [], fingerprint: "c".repeat(64) };
  let startCount = 0;
  let finishCount = 0;
  let evidenceWrites = 0;
  const session = {
    runId: uuid(44),
    isolation: { directories: { desktopProfile: "/private/tmp/profile" } },
    preflight: { checks: {} },
    prepare: async () => {
      controller.abort("INTERRUPTED");
      return { status: "PREPARED" };
    },
    start: async () => { startCount += 1; return { status: "STARTED" }; },
    finish: async () => {
      finishCount += 1;
      return { status: "FINISHED", removed: true, budgets: null };
    },
    assertOutputSafe: () => {}
  };
  const result = await runFinalAcceptance({
    argv: ["--run-final-acceptance"], env: authEnv(), signal: controller.signal,
    repositoryRoot: "/private/tmp/jarvis-final-controller",
    dependencies: {
      readCandidateState: async () => ({ branch: "codex/phase9b-desktop-golden-path", candidateSha, clean: true }),
      readFrozenArtifactBinding: async () => frozen,
      createArtifactBinding: async () => frozen,
      readBaselineSha: async () => "b".repeat(40),
      createDesktopProcessCapture: () => ({ spawnProcess: () => {}, getCurrent: () => undefined }),
      createSession: () => session,
      writeEvidence: async () => { evidenceWrites += 1; }
    }
  });
  assert.equal(startCount, 0);
  assert.equal(finishCount, 1);
  assert.equal(evidenceWrites, 0);
  assert.equal(result.status, "LIVE_PARTIAL");
  assert.equal(result.executionStatus, "STOPPED");
  assert.equal(result.failureCode, "VALIDATION_FAILED");
  assert.equal(result.budgetObserved, false);
  assert.equal(result.budgetValid, false);
  assert.equal(result.evidenceWritten, false);
});

test("a budget-exhausted finish records the actual cleanup outcome independently", async () => {
  const frozen = { schemaVersion: 1, candidateSha, entries: [], fingerprint: "c".repeat(64) };
  let writtenEvidence;
  let cleaned = false;
  const session = {
    runId: uuid(45),
    isolation: { directories: {
      desktopProfile: "/private/tmp/profile", database: "/private/tmp/database", allowedRoot: "/private/tmp/allowed"
    } },
    privatePaths: { nonceFixturePath: "/private/tmp/missing/phase9b-nonce-fixture.json" },
    preflight: { checks: {} },
    prepare: async () => ({ status: "PREPARED" }),
    start: async () => ({ status: "STARTED", installation: { status: "PASS", labelsConfigured: true } }),
    finish: async () => ({
      status: "LIVE_BUDGET_EXHAUSTED", cleaned, budgets: fullBudget(),
      ...(cleaned ? {} : { cleanupErrorCategory: "CLEANUP_FAILED" })
    }),
    assertOutputSafe: () => {}
  };
  const run = () => runFinalAcceptance({
    argv: ["--run-final-acceptance"], env: authEnv(),
    repositoryRoot: "/private/tmp/jarvis-final-controller",
    dependencies: {
      readCandidateState: async () => ({ branch: "codex/phase9b-desktop-golden-path", candidateSha, clean: true }),
      readFrozenArtifactBinding: async () => frozen,
      createArtifactBinding: async () => frozen,
      readBaselineSha: async () => "b".repeat(40),
      allocateLoopbackPort: async () => ({ host: "127.0.0.1", port: 43210 }),
      createDesktopProcessCapture: () => ({ spawnProcess: () => {}, getCurrent: () => undefined }),
      createSession: () => session,
      productHelpers: {},
      writeEvidence: async ({ evidence }) => {
        writtenEvidence = evidence;
        return { directory: "/private/tmp/evidence" };
      },
      validateEvidence: async () => {}
    }
  });
  const result = await run();
  assert.equal(result.status, "LIVE_BUDGET_EXHAUSTED");
  assert.equal(result.failureCode, "BUDGET_EXHAUSTED");
  assert.equal(result.cleanupPassed, false);
  assert.equal(result.budgetObserved, true);
  assert.equal(result.budgetValid, true);
  assert.equal(result.evidenceWritten, true);
  assert.ok(writtenEvidence.errors.some((error) => error.category === "BUDGET_EXHAUSTED"));
  assert.ok(writtenEvidence.errors.some((error) => error.category === "CLEANUP_FAILED"));
  cleaned = true;
  const drained = await run();
  assert.equal(drained.status, "LIVE_BUDGET_EXHAUSTED");
  assert.equal(drained.failureCode, "BUDGET_EXHAUSTED");
  assert.equal(drained.cleanupPassed, true);
  assert.ok(writtenEvidence.errors.some((error) => error.category === "BUDGET_EXHAUSTED"));
  assert.ok(!writtenEvidence.errors.some((error) => error.category === "CLEANUP_FAILED"));
});

test("evidence write failure cannot leave a passing result without its fixed failure code", async () => {
  const frozen = { schemaVersion: 1, candidateSha, entries: [], fingerprint: "c".repeat(64) };
  let writeCalls = 0;
  const session = {
    runId: uuid(46),
    isolation: { directories: { desktopProfile: "/private/tmp/profile" } },
    preflight: { checks: {} },
    prepare: async () => ({ status: "PREPARED" }),
    start: async () => ({ status: "STARTED", installation: { status: "PASS", labelsConfigured: true } }),
    finish: async () => ({ status: "FINISHED", removed: true, budgets: fullBudget() }),
    assertOutputSafe: () => {}
  };
  const result = await runFinalAcceptance({
    argv: ["--run-final-acceptance"], env: authEnv(),
    repositoryRoot: "/private/tmp/jarvis-final-controller",
    dependencies: {
      readCandidateState: async () => ({ branch: "codex/phase9b-desktop-golden-path", candidateSha, clean: true }),
      readFrozenArtifactBinding: async () => frozen,
      createArtifactBinding: async () => frozen,
      readBaselineSha: async () => "b".repeat(40),
      allocateLoopbackPort: async () => ({ host: "127.0.0.1", port: 43210 }),
      createDesktopProcessCapture: () => ({ spawnProcess: () => {}, getCurrent: () => undefined }),
      createSession: (options) => {
        assert.equal(options.finalAcceptance, true);
        assert.equal(options.budgetOptions.delegationAttempts, 6);
        return session;
      },
      runFinalScenarioFlow: async ({ results }) => {
        for (const id of ids) results.push(createFinalScenarioEvidence(id, { observed: true, status: "PASS" }));
        return { stopped: false, normalQuitPassed: true };
      },
      writeEvidence: async () => { writeCalls += 1; throw new Error("fixture writer failure"); }
    }
  });
  assert.equal(writeCalls, 1);
  assert.equal(result.status, "FAIL");
  assert.equal(result.failureCode, "VALIDATION_FAILED");
  assert.equal(result.cleanupPassed, true);
  assert.equal(result.bindingPassed, true);
  assert.equal(result.budgetValid, true);
  assert.equal(result.evidenceWritten, false);
});

test("binding hashes package trees and detects any post-run change", async (t) => {
  const fixture = await makeBindingFixture(t);
  const first = await createArtifactBinding(fixture.input);
  assert.equal(first.entries.length, 4 + FINAL_CONTROLLER_SOURCES.length);
  assert.equal(sameArtifactBinding(first, first), true);
  await writeFile(join(fixture.packageRoots.desktop, "Contents", "app.bin"), "changed");
  const second = await createArtifactBinding(fixture.input);
  assert.equal(sameArtifactBinding(first, second), false);
});

test("frozen binding must be owner-only, candidate-bound, and older than final auth", async (t) => {
  const fixture = await makeBindingFixture(t);
  const binding = await createArtifactBinding(fixture.input);
  const bindingPath = join(fixture.root, "frozen-binding.json");
  const authPath = join(fixture.root, "final-auth.json");
  await writeFile(bindingPath, JSON.stringify(binding), { mode: 0o600 });
  await writeFile(authPath, "{}", { mode: 0o600 });
  const later = new Date(Date.now() + 2_000);
  await utimes(authPath, later, later);
  const accepted = await readFrozenArtifactBinding(bindingPath, candidateSha, authPath);
  assert.equal(sameArtifactBinding(binding, accepted), true);
  await assert.rejects(readFrozenArtifactBinding(bindingPath, "b".repeat(40), authPath));
  await chmod(bindingPath, 0o644);
  await assert.rejects(readFrozenArtifactBinding(bindingPath, candidateSha, authPath));
});

test("credential filenames and outward symlinks fail before any hashing", async (t) => {
  const fixture = await makeBindingFixture(t);
  let hashes = 0;
  const hashFile = async (path) => {
    hashes += 1;
    return await sha256File(path);
  };
  await writeFile(join(fixture.packageRoots.desktop, "secrets.json"), "fixture only");
  await assert.rejects(createArtifactBinding({ ...fixture.input, hashFile }));
  assert.equal(hashes, 0);
  await rm(join(fixture.packageRoots.desktop, "secrets.json"));

  const outside = join(fixture.root, "outside.txt");
  await writeFile(outside, "fixture only");
  await symlink(outside, join(fixture.packageRoots.desktop, "external-link"));
  hashes = 0;
  await assert.rejects(createArtifactBinding({ ...fixture.input, hashFile }));
  assert.equal(hashes, 0);
});

async function makeBindingFixture(t) {
  const root = await mkdtemp(join(tmpdir(), "phase9b-final-binding-"));
  t.after(async () => await rm(root, { recursive: true, force: true }));
  const packageRoots = {
    desktop: join(root, "Jarvis.app"),
    api: join(root, "api"),
    deviceNode: join(root, "device-node")
  };
  await mkdir(join(packageRoots.desktop, "Contents"), { recursive: true });
  await mkdir(packageRoots.api, { recursive: true });
  await mkdir(packageRoots.deviceNode, { recursive: true });
  await writeFile(join(packageRoots.desktop, "Contents", "app.bin"), "desktop fixture");
  await writeFile(join(packageRoots.api, "Jarvis.Api"), "api fixture");
  await writeFile(join(packageRoots.deviceNode, "Jarvis.DeviceNode"), "device fixture");
  for (const relativePath of FINAL_CONTROLLER_SOURCES) {
    const sourcePath = join(root, relativePath);
    await mkdir(dirname(sourcePath), { recursive: true });
    await writeFile(sourcePath, relativePath);
  }
  return {
    root,
    packageRoots,
    input: {
      repositoryRoot: root,
      candidateSha,
      packageRoots
    }
  };
}

function uuid(value) {
  return `123e4567-e89b-42d3-a456-${String(value).padStart(12, "0")}`;
}

async function makeScenarioFlowFixture(t, {
  messageProgress = { count: 0, maxSequence: 0 },
  realtimeStatuses = ["connected", "connecting", "error"]
} = {}) {
  const root = await mkdtemp(join(tmpdir(), "phase9b-final-flow-"));
  t.after(async () => await rm(root, { recursive: true, force: true }));
  const database = join(root, "database");
  const allowedRoot = join(root, "allowed");
  const desktopProfile = join(root, "desktop-profile");
  await Promise.all([mkdir(database), mkdir(allowedRoot), mkdir(desktopProfile)]);
  const nonceFixturePath = join(allowedRoot, "phase9b-nonce-fixture.json");
  await writeFile(nonceFixturePath, JSON.stringify({ schemaVersion: 1, nonce: uuid(250) }), { mode: 0o600 });
  let realtimeReadCount = 0;
  let connectCount = 0;
  const clicks = [];
  const page = {
    async readTestId(testId) {
      if (testId === "phase9b-realtime-status") {
        const value = realtimeStatuses[Math.min(realtimeReadCount, realtimeStatuses.length - 1)];
        realtimeReadCount += 1;
        return value;
      }
      if (testId === "phase9b-app-status") return "ready";
      if (testId === "phase9b-device-status") return "online";
      if (testId === "phase9b-realtime-remote-track-count") return 1;
      if (testId === "phase9b-conversation-id") return uuid(251);
      if (testId === "phase9b-task-count") return 0;
      throw new Error("unexpected fixed test id");
    },
    async clickTestId(testId) { clicks.push(testId); },
    async fillFixtureInput() { return true; },
    async selectAlpha() { return true; },
    async hasCancelledTask() { return false; },
    async hasPendingInput() { return false; },
    async answerPendingInput() { return false; },
    async pauseSignalR() { return "paused"; },
    async resumeSignalR() { return "connected"; },
    async getSignalRState() { return "connected"; },
    async close() {}
  };
  const session = {
    isolation: { directories: { database, allowedRoot, desktopProfile } },
    privatePaths: { nonceFixturePath },
    assertOutputSafe() {},
    async observe() {
      return {
        status: "OBSERVED",
        services: { api: "started", deviceNode: "started", desktop: "started" },
        api: { live: true, ready: true, database: true },
        device: { registered: true, online: 1 }
      };
    }
  };
  return {
    clicks,
    connectCount: () => connectCount,
    realtimeReads: () => realtimeReadCount,
    flowArgs(results) {
      return {
        session,
        options: { desktopAppPath: "/private/tmp/Jarvis.app" },
        startResult: { installation: { status: "PASS", labelsConfigured: true } },
        port: 43210,
        dependencies: {
          connectDesktop: async () => { connectCount += 1; return page; },
          sleep: async () => {}
        },
        productHelpers: {
          readDatabaseFacts: async () => ({
            tasks: [], conversationCount: 0, messageProgress,
            sessions: [], normalizedMessages: [], executions: [], inputs: [], events: [], notifications: []
          }),
          validateRealtimeSessions: () => true,
          validatePending: () => {}, validateCompleted: () => {}
        },
        capture: {}, results
      };
    }
  };
}

function restorationFacts(identity, artifactPath, artifactHash, artifactSize, approvalStatus) {
  const pending = approvalStatus === 0;
  const taskId = identity.taskId;
  const executionId = identity.executionId;
  return {
    tasks: [{ Id: taskId, ConversationId: uuid(100), CreatedByMessageId: uuid(101), WorkerKind: 2,
      Status: pending ? 3 : 7 }],
    executions: [{ Id: executionId, TaskId: taskId, WorkerKind: 2, Status: pending ? 2 : 4,
      CodexThreadId: `thread-${taskId.slice(-4)}`, CodexTurnId: `turn-${taskId.slice(-4)}`,
      ArtifactManifestJson: JSON.stringify(artifactPath === null ? [] : [{
        Path: artifactPath, Size: artifactSize, Sha256: artifactHash
      }]) }],
    inputs: [],
    approvals: [{ Id: identity.approvalId, TaskId: taskId, ExecutionId: executionId,
      Kind: 1, Status: approvalStatus, Scope: pending ? null : 0 }],
    notifications: [],
    events: [{ EventType: pending ? "approval.requested" : "approval.approved",
      ClientEventId: `event-${taskId.slice(-4)}` }]
  };
}

function fullBudget(overrides = {}) {
  return {
    limits: { providerRequests: 12, realtimeConnections: 4, delegationAttempts: 6, codexTasks: 5, retries: 2 },
    used: { providerRequests: 3, realtimeConnections: 2, delegationAttempts: 1, codexTasks: 4, retries: 0, ...overrides }
  };
}
