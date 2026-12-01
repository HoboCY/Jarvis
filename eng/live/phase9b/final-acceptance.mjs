import { createHash, randomUUID } from "node:crypto";
import { execFile as execFileCallback } from "node:child_process";
import { lstat, readFile, readlink, readdir, realpath } from "node:fs/promises";
import { promisify } from "node:util";
import { basename, dirname, isAbsolute, join, relative, resolve, sep } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import desktopPackage from "../../../src/clients/desktop/package.json" with { type: "json" };
import { hasConfirmedAttachmentRead, PRIMER_MESSAGE, selectPrimerMessage, taskInputPrompt, unreadNotificationCount } from "./product-acceptance.mjs";
import { FINAL_ACCEPTANCE_BUDGETS } from "./budgets.mjs";
import { verifyNativeWriteIsolation } from "./native-write-isolation.mjs";
import { createInteractiveSession } from "./interactive.mjs";
import { ProcessSupervisor } from "./process-supervisor.mjs";
import { allocateLoopbackPort } from "./isolation.mjs";
import {
  createDesktopAutomationDriver,
  DESKTOP_AUTOMATION_ACTION_IDS,
  DESKTOP_AUTOMATION_TEST_IDS
} from "./desktop-automation.mjs";
import {
  createEvidence,
  REQUIRED_SCENARIO_IDS,
  scanKnownSecrets,
  validateEvidenceBundle,
  writeLiveEvidence
} from "./evidence.mjs";
import { assertArtifactEntryAllowed } from "../../scripts/artifact-file-policy.mjs";
import { sha256File } from "../../scripts/release-manifest.mjs";

const execFile = promisify(execFileCallback);
const SECURITY_STATUS = "RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE";
const CANDIDATE_PATTERN = /^[a-f0-9]{40}$/;
const SHA256_PATTERN = /^[a-f0-9]{64}$/;
const UUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
const REALTIME_UI_STATES = new Set(["disconnected", "connecting", "connected"]);
const FINAL_FLAG = "--run-final-acceptance";
const FINAL_RUNTIME_TIMEOUT_MS = 30 * 60 * 1000;
const FINAL_ROTATION_AFTER_MS = 90_000;
const SCENARIO_IDS = Object.freeze([...REQUIRED_SCENARIO_IDS]);
export const FINAL_CONTROLLER_SOURCES = Object.freeze([
  "eng/live/phase9b/final-acceptance.mjs",
  "eng/live/phase9b/product-acceptance.mjs",
  "eng/live/phase9b/desktop-automation.mjs",
  "eng/live/phase9b/interactive.mjs",
  "eng/live/phase9b/launchd-supervisor.mjs",
  "eng/live/phase9b/native-write-isolation.mjs",
  "eng/live/phase9b/native-write-profile/NativeWriteProfile.csproj",
  "eng/live/phase9b/native-write-profile/Program.cs"
]);
const FAILURE_CODES = new Set([
  "APPROVAL_POLICY_MISMATCH", "APPROVAL_REQUEST_MISMATCH",
  "BLOCKED_CODEX_AUTH", "BLOCKED_PROVIDER_ACCESS", "BLOCKED_PROVIDER_CONFIG",
  "BLOCKED_SECURITY_REMEDIATION", "BLOCKED_TOOLCHAIN", "BUDGET_EXHAUSTED",
  "CLEANUP_FAILED", "CODEX_PENDING_INTERACTION_NOT_RESUMABLE", "DATABASE_OBSERVATION_FAILED",
  "DESKTOP_DEBUGGER_UNAVAILABLE", "FIXTURE_INVALID", "INTERRUPTED",
  "INVALID_LIVE_CONFIGURATION", "OFFLINE_GATES_REQUIRED", "PROCESS_ERROR",
  "PREEXISTING_TASK", "REALTIME_UNAVAILABLE", "SCENARIO_DRIVER_FAILED", "SCENARIO_DRIVER_UNAVAILABLE",
  "SERVICE_UNREADY",
  "SECRET_DETECTED", "TASK_ORIGIN_INVALID", "TIMEOUT", "UI_OPERATION_UNAVAILABLE", "UNEXPECTED_DUPLICATE", "USER_INPUT_INVALID",
  "UNSUPPORTED_DEEPSEEK_BACKGROUND", "VALIDATION_FAILED"
]);
const ERROR_CATEGORIES = new Set([
  "APPROVAL_POLICY_MISMATCH", "APPROVAL_REQUEST_MISMATCH",
  "BLOCKED_CODEX_AUTH", "BLOCKED_PROVIDER_ACCESS", "BLOCKED_PROVIDER_CONFIG",
  "BLOCKED_SECURITY_REMEDIATION", "BLOCKED_TOOLCHAIN", "BUDGET_EXHAUSTED",
  "CLEANUP_FAILED", "CODEX_PENDING_INTERACTION_NOT_RESUMABLE", "DATABASE_OBSERVATION_FAILED",
  "DESKTOP_DEBUGGER_UNAVAILABLE", "FIXTURE_INVALID",
  "INTERRUPTED", "MISSING_CREDENTIALS", "PREEXISTING_TASK", "PROCESS_ERROR", "REALTIME_UNAVAILABLE",
  "SERVICE_UNREADY",
  "SCENARIO_DRIVER_FAILED", "SCENARIO_DRIVER_UNAVAILABLE", "SECRET_DETECTED", "TIMEOUT",
  "TASK_ORIGIN_INVALID", "UI_OPERATION_UNAVAILABLE", "UNEXPECTED_DUPLICATE",
  "UNSUPPORTED_DEEPSEEK_BACKGROUND", "USER_INPUT_INVALID", "VALIDATION_FAILED", "UNVERIFIED"
]);
const EVIDENCE_ERROR_CATEGORIES = new Set([
  "MISSING_CREDENTIALS", "BLOCKED_CREDENTIALS", "BLOCKED_PROVIDER_ACCESS", "BLOCKED_CODEX_AUTH",
  "BLOCKED_SECURITY_REMEDIATION", "SCENARIO_DRIVER_UNAVAILABLE", "SCENARIO_DRIVER_FAILED", "TIMEOUT",
  "BUDGET_EXHAUSTED", "CODEX_PENDING_INTERACTION_NOT_RESUMABLE", "UNSUPPORTED_DEEPSEEK_BACKGROUND",
  "PROCESS_START_FAILED", "PROCESS_ERROR", "SECRET_DETECTED", "INVALID_PROVIDER_CONFIG",
  "INVALID_AUTOMATION_OUTPUT", "BLOCKED_TOOLCHAIN", "PLATFORM_UNSUPPORTED", "VALIDATION_FAILED",
  "CLEANUP_FAILED", "UNVERIFIED"
]);
const EVIDENCE_ERROR_REMAP = Object.freeze({
  APPROVAL_POLICY_MISMATCH: "VALIDATION_FAILED",
  APPROVAL_REQUEST_MISMATCH: "VALIDATION_FAILED",
  BLOCKED_PROVIDER_CONFIG: "INVALID_PROVIDER_CONFIG",
  DATABASE_OBSERVATION_FAILED: "SCENARIO_DRIVER_FAILED",
  DESKTOP_DEBUGGER_UNAVAILABLE: "SCENARIO_DRIVER_FAILED",
  FIXTURE_INVALID: "VALIDATION_FAILED",
  INTERRUPTED: "TIMEOUT",
  INVALID_LIVE_CONFIGURATION: "VALIDATION_FAILED",
  PREEXISTING_TASK: "VALIDATION_FAILED",
  REALTIME_UNAVAILABLE: "SCENARIO_DRIVER_FAILED",
  SERVICE_UNREADY: "PROCESS_ERROR",
  TASK_ORIGIN_INVALID: "VALIDATION_FAILED",
  UI_OPERATION_UNAVAILABLE: "SCENARIO_DRIVER_FAILED",
  UNEXPECTED_DUPLICATE: "VALIDATION_FAILED",
  USER_INPUT_INVALID: "VALIDATION_FAILED"
});
const DEFAULT_PROVIDER_METADATA = Object.freeze({
  electronVersion: desktopPackage.devDependencies.electron,
  realtimeProvider: "AzureOpenAI",
  realtimeModel: "gpt-realtime-2.1-mini",
  realtimeVoice: "alloy",
  responsesProvider: "DeepSeek",
  responsesModel: "deepseek-v4-flash",
  summarizerModel: "deepseek-v4-flash"
});

export function finalAcceptanceGate(argv, env) {
  return Array.isArray(argv) && argv.length === 1 && argv[0] === FINAL_FLAG
    && env !== null && typeof env === "object" && !Array.isArray(env)
    && env.PHASE9BR_OFFLINE_DESKTOP_GATES_PASSED === "1";
}

export function finalSessionOptions(env, repositoryRoot = process.cwd()) {
  if (!env || typeof env !== "object" || Array.isArray(env)
      || env.PHASE9B_TARGETED_AUTH_METADATA !== undefined
      || env.PHASE9B_CODEX_HOME !== undefined
      || env.PHASE9B_ISOLATED_CODEX_HOME !== undefined) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  const paths = {
    codexPath: env.PHASE9B_CODEX_PATH,
    userSecretsPath: env.PHASE9B_PROVIDER_CONFIG_FILE,
    finalAuthMetadataPath: env.PHASE9B_FINAL_AUTH_METADATA,
    artifactBindingPath: env.PHASE9B_FINAL_ARTIFACT_BINDING,
    apiBinaryPath: env.PHASE9B_API_PATH,
    deviceNodePath: env.PHASE9B_DEVICE_NODE_PATH,
    desktopAppPath: env.PHASE9B_DESKTOP_APP_PATH
  };
  if (Object.values(paths).some((value) => typeof value !== "string" || value.length === 0
      || !isAbsolute(value) || /[\0\r\n]/.test(value))) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  if (typeof paths.artifactBindingPath !== "string" || !isAbsolute(paths.artifactBindingPath)
      || /[\0\r\n]/.test(paths.artifactBindingPath)) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  const candidateSha = env.PHASE9B_FINAL_CANDIDATE_SHA;
  if (!CANDIDATE_PATTERN.test(candidateSha ?? "")) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  if (env.PHASE9B_SECURITY_REMEDIATION_STATUS !== SECURITY_STATUS) {
    throw safeError("BLOCKED_SECURITY_REMEDIATION");
  }
  const preflightProviderCalls = env.PHASE9B_PROVIDER_PREFLIGHT_CALLS === undefined
    ? 0 : Number(env.PHASE9B_PROVIDER_PREFLIGHT_CALLS);
  if (!Number.isSafeInteger(preflightProviderCalls) || preflightProviderCalls < 0 || preflightProviderCalls > 12) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  return {
    repositoryRoot: resolve(repositoryRoot),
    ...paths,
    desktopExecutablePath: join(paths.desktopAppPath, "Contents", "MacOS", "Jarvis"),
    rotationAfterMs: FINAL_ROTATION_AFTER_MS,
    finalCandidateSha: candidateSha,
    securityRemediationStatus: SECURITY_STATUS,
    preflightProviderCalls,
    useLaunchd: true,
    budgetOptions: FINAL_ACCEPTANCE_BUDGETS
  };
}

export async function readCandidateState(repositoryRoot, run = execFile) {
  const root = resolve(repositoryRoot);
  const [branch, sha, status] = await Promise.all([
    run("git", ["branch", "--show-current"], { cwd: root, maxBuffer: 16 * 1024 }),
    run("git", ["rev-parse", "HEAD"], { cwd: root, maxBuffer: 16 * 1024 }),
    run("git", ["status", "--porcelain=v1", "--untracked-files=all"], { cwd: root, maxBuffer: 2 * 1024 * 1024 })
  ]);
  return {
    branch: branch.stdout.trim(),
    candidateSha: sha.stdout.trim(),
    clean: status.stdout.length === 0
  };
}

export function assertFrozenCandidate(state, expectedSha) {
  if (state?.branch !== "codex/phase9b-desktop-golden-path"
      || state.candidateSha !== expectedSha || state.clean !== true
      || !CANDIDATE_PATTERN.test(expectedSha ?? "")) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
}

export async function createArtifactBinding({
  repositoryRoot,
  candidateSha,
  packageRoots,
  controllerSources = FINAL_CONTROLLER_SOURCES,
  hashFile = sha256File
} = {}) {
  const repo = resolve(repositoryRoot ?? "");
  if (!isAbsolute(repositoryRoot ?? "") || !CANDIDATE_PATTERN.test(candidateSha ?? "")
      || typeof hashFile !== "function") throw safeError("INVALID_LIVE_CONFIGURATION");
  const canonicalRepositoryRoot = await realpath(repo);
  const expectedKinds = ["desktop", "api", "deviceNode"];
  if (!packageRoots || Object.keys(packageRoots).sort().join(",") !== expectedKinds.slice().sort().join(",")
      || !Array.isArray(controllerSources) || controllerSources.length !== FINAL_CONTROLLER_SOURCES.length
      || new Set(controllerSources).size !== controllerSources.length) throw safeError("INVALID_LIVE_CONFIGURATION");

  const manifests = [];
  const canonicalRoots = new Map();
  for (const kind of expectedKinds) {
    const root = packageRoots[kind];
    if (typeof root !== "string" || !isAbsolute(root)) throw safeError("INVALID_LIVE_CONFIGURATION");
    const canonical = await realpath(root);
    const metadata = await lstat(canonical);
    if (!metadata.isDirectory() || metadata.isSymbolicLink()) throw safeError("VALIDATION_FAILED");
    assertArtifactEntryAllowed(basename(canonical));
    for (const other of canonicalRoots.values()) {
      if (isWithin(canonical, other) || isWithin(other, canonical)) throw safeError("VALIDATION_FAILED");
    }
    canonicalRoots.set(kind, canonical);
    manifests.push(...await enumeratePackageTree(kind, canonical));
  }
  for (const source of controllerSources) {
    if (typeof source !== "string" || source.length === 0 || isAbsolute(source)
        || source.split(/[\\/]/).includes("..")) throw safeError("INVALID_LIVE_CONFIGURATION");
    const path = resolve(repo, source);
    if (!isWithin(path, repo)) throw safeError("INVALID_LIVE_CONFIGURATION");
    assertArtifactEntryAllowed(source);
    const metadata = await lstat(path);
    if (!metadata.isFile() || metadata.isSymbolicLink()
        || !isWithin(await realpath(path), canonicalRepositoryRoot)) {
      throw safeError("VALIDATION_FAILED");
    }
    manifests.push({
      component: "controller",
      path: source.replaceAll("\\", "/"),
      absolutePath: path,
      bytes: metadata.size,
      type: "file"
    });
  }

  // All names and links are checked before the first package/source byte is read.
  const entries = [];
  for (const item of manifests.sort((left, right) => left.path.localeCompare(right.path))) {
    let digest;
    if (item.type === "file") {
      const current = await lstat(item.absolutePath);
      if (!current.isFile() || current.isSymbolicLink() || current.size !== item.bytes) {
        throw safeError("VALIDATION_FAILED");
      }
      digest = await hashFile(item.absolutePath);
    } else if (item.type === "symlink") {
      const target = await realpath(item.absolutePath);
      if (!isWithin(target, canonicalRoots.get(item.component))
          || relative(canonicalRoots.get(item.component), target) !== item.targetPath) {
        throw safeError("VALIDATION_FAILED");
      }
      digest = createHash("sha256").update(item.linkText).digest("hex");
    } else {
      digest = createHash("sha256").update("").digest("hex");
    }
    if (!SHA256_PATTERN.test(digest)) throw safeError("VALIDATION_FAILED");
    entries.push({ component: item.component, path: item.path, bytes: item.bytes, sha256: digest });
  }
  const fingerprint = createHash("sha256").update(JSON.stringify(entries)).digest("hex");
  return { schemaVersion: 1, candidateSha, entries, fingerprint };
}

export function sameArtifactBinding(before, after) {
  return before?.schemaVersion === 1 && after?.schemaVersion === 1
    && before.candidateSha === after.candidateSha
    && before.fingerprint === after.fingerprint
    && JSON.stringify(before.entries) === JSON.stringify(after.entries);
}

export async function readFrozenArtifactBinding(path, candidateSha, finalAuthMetadataPath) {
  if (typeof path !== "string" || !isAbsolute(path)
      || !CANDIDATE_PATTERN.test(candidateSha ?? "")
      || typeof finalAuthMetadataPath !== "string" || !isAbsolute(finalAuthMetadataPath)) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  let metadata;
  let authMetadata;
  try {
    metadata = await lstat(path);
    authMetadata = await lstat(finalAuthMetadataPath);
  } catch {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  const ownerId = typeof process.getuid === "function" ? process.getuid() : undefined;
  if (!metadata.isFile() || metadata.isSymbolicLink() || (metadata.mode & 0o077) !== 0
      || ownerId !== undefined && metadata.uid !== ownerId
      || metadata.size < 2 || metadata.size > 2 * 1024 * 1024
      || !authMetadata.isFile() || authMetadata.isSymbolicLink()
      || metadata.mtimeMs > authMetadata.mtimeMs) {
    throw safeError("VALIDATION_FAILED");
  }
  let value;
  try {
    value = JSON.parse(await readFile(path, "utf8"));
  } catch {
    throw safeError("VALIDATION_FAILED");
  }
  if (!plainObject(value) || Object.keys(value).sort().join(",") !== "candidateSha,entries,fingerprint,schemaVersion"
      || value.schemaVersion !== 1 || value.candidateSha !== candidateSha
      || !Array.isArray(value.entries) || value.entries.length < 1 || value.entries.length > 100_000
      || !SHA256_PATTERN.test(value.fingerprint ?? "")) {
    throw safeError("VALIDATION_FAILED");
  }
  const components = new Set(["desktop", "api", "deviceNode", "controller"]);
  const seenPaths = new Set();
  const entries = [];
  for (const item of value.entries) {
    if (!plainObject(item) || Object.keys(item).sort().join(",") !== "bytes,component,path,sha256"
        || !components.has(item.component) || typeof item.path !== "string"
        || item.path.length === 0 || isAbsolute(item.path) || item.path.split(/[\\/]/).includes("..")
        || item.path.includes("\0") || seenPaths.has(item.path)
        || !Number.isSafeInteger(item.bytes) || item.bytes < 0
        || !SHA256_PATTERN.test(item.sha256 ?? "")) {
      throw safeError("VALIDATION_FAILED");
    }
    assertArtifactEntryAllowed(item.path);
    seenPaths.add(item.path);
    entries.push({ component: item.component, path: item.path, bytes: item.bytes, sha256: item.sha256 });
  }
  const sortedPaths = entries.map((item) => item.path).sort((left, right) => left.localeCompare(right));
  if (entries.some((item, index) => item.path !== sortedPaths[index])) {
    throw safeError("VALIDATION_FAILED");
  }
  const fingerprint = createHash("sha256").update(JSON.stringify(entries)).digest("hex");
  if (fingerprint !== value.fingerprint) throw safeError("VALIDATION_FAILED");
  return { schemaVersion: 1, candidateSha, entries, fingerprint };
}

export function classifyFinalAcceptance({
  scenarios,
  cleanupPassed,
  bindingPassed,
  budget,
  budgetFailure = false,
  stopped = false
} = {}) {
  const values = Array.isArray(scenarios) ? scenarios : [];
  const byId = new Map(values.map((scenario) => [scenario?.id, scenario]));
  const complete = values.length === SCENARIO_IDS.length
    && byId.size === SCENARIO_IDS.length
    && values.every((scenario) => SCENARIO_IDS.includes(scenario?.id))
    && SCENARIO_IDS.every((id) => {
    const scenario = byId.get(id);
    return scenario?.observed === true && ["PASS", "FAIL", "BLOCKED"].includes(scenario.status);
  });
  const allPass = complete && SCENARIO_IDS.every((id) => byId.get(id).status === "PASS");
  const budgetValid = validBudget(budget);
  const budgetExhausted = budgetFailure === true || exceededBudget(budget);
  const status = budgetExhausted
    ? "LIVE_BUDGET_EXHAUSTED"
    : complete && SCENARIO_IDS.some((id) => byId.get(id).status === "FAIL")
      ? "FAIL"
      : allPass && cleanupPassed === true && bindingPassed === true && budgetValid && stopped !== true
        ? "PASS"
        : "LIVE_PARTIAL";
  return {
    status,
    executionStatus: complete && stopped !== true ? "COMPLETE" : "STOPPED",
    complete,
    allPass,
    cleanupPassed: cleanupPassed === true,
    bindingPassed: bindingPassed === true,
    budgetValid
  };
}

export async function runFinalAcceptance({
  argv = process.argv.slice(2), env = process.env, repositoryRoot = process.cwd(), signal, dependencies = {}
} = {}) {
  if (!finalAcceptanceGate(argv, env)) return terminalResult("BLOCKED", "OFFLINE_GATES_REQUIRED");
  let options;
  try { options = finalSessionOptions(env, repositoryRoot); }
  catch (error) { return terminalResult("BLOCKED", safeFailureCode(error)); }

  const startedAtUtc = new Date().toISOString();
  const runId = randomUUID();
  const results = [];
  let failureCode;
  let stopped = false;
  let beforeBinding;
  let launchBinding;
  let afterBinding;
  let afterState;
  let baselineSha;
  let finishResult;
  let startResult;
  let page;
  let capture;
  let session;
  let productHelpers;
  let normalQuitPassed = false;

  try {
    const readState = dependencies.readCandidateState ?? readCandidateState;
    const createBinding = dependencies.createArtifactBinding ?? createArtifactBinding;
    assertFrozenCandidate(await readState(repositoryRoot), options.finalCandidateSha);
    checkAbort(signal);
    baselineSha = dependencies.readBaselineSha
      ? await dependencies.readBaselineSha(resolve(repositoryRoot))
      : await readBaselineSha(resolve(repositoryRoot));
    if (!/^[a-f0-9]{40,64}$/.test(baselineSha ?? "")) throw safeError("VALIDATION_FAILED");
    checkAbort(signal);
    const frozenBinding = await (dependencies.readFrozenArtifactBinding ?? readFrozenArtifactBinding)(
      options.artifactBindingPath, options.finalCandidateSha, options.finalAuthMetadataPath);
    checkAbort(signal);
    beforeBinding = await createBinding(bindingArguments(options, dependencies));
    checkAbort(signal);
    if (!sameArtifactBinding(frozenBinding, beforeBinding)) throw safeError("VALIDATION_FAILED");

    productHelpers = dependencies.productHelpers ?? await import("./product-acceptance.mjs");
  const captureDesktop = dependencies.createDesktopProcessCapture ?? productHelpers.createDesktopProcessCapture;
    if (typeof captureDesktop !== "function") throw safeError("SCENARIO_DRIVER_UNAVAILABLE");
    capture = captureDesktop(options.desktopExecutablePath, dependencies.spawnProcess);
    options.processSupervisor = new ProcessSupervisor({ spawnProcess: capture.spawnProcess });

    options.finalAcceptance = true;
    session = (dependencies.createSession ?? createInteractiveSession)(options);
    if (signal?.aborted) throw safeError("INTERRUPTED");
    const prepared = await session.prepare();
    checkAbort(signal);
    if (prepared?.status !== "PREPARED") throw safeError(mapSessionFailure(prepared?.status));
    const portInfo = await (dependencies.allocateLoopbackPort ?? allocateLoopbackPort)();
    checkAbort(signal);
    if (portInfo?.host !== "127.0.0.1" || !Number.isSafeInteger(portInfo.port)
        || portInfo.port < 1 || portInfo.port > 65_535) throw safeError("DESKTOP_DEBUGGER_UNAVAILABLE");
    const isolation = session.isolation;
    if (!isolation?.directories?.desktopProfile) throw safeError("INVALID_LIVE_CONFIGURATION");
    options.desktopArguments = [
      "--phase9b-live", "--force-renderer-accessibility", "--phase9b-observe-realtime",
      `--user-data-dir=${isolation.directories.desktopProfile}`,
      "--remote-debugging-address=127.0.0.1", `--remote-debugging-port=${portInfo.port}`
    ];

    assertFrozenCandidate(await readState(repositoryRoot), options.finalCandidateSha);
    checkAbort(signal);
    launchBinding = await createBinding(bindingArguments(options, dependencies));
    checkAbort(signal);
    if (!sameArtifactBinding(frozenBinding, launchBinding)) throw safeError("VALIDATION_FAILED");
    startResult = await session.start();
    checkAbort(signal);
    if (startResult?.status !== "STARTED" || startResult.installation?.status !== "PASS"
        || startResult.installation?.labelsConfigured !== true) {
      throw safeError(mapSessionFailure(startResult?.status));
    }
    const executeScenarioFlow = dependencies.runFinalScenarioFlow ?? runFinalScenarioFlow;
    const flow = await executeScenarioFlow({
      session, options, startResult, port: portInfo.port, signal, dependencies,
      productHelpers, capture, onPage: (value) => { page = value; }, results
    });
    checkAbort(signal);
    normalQuitPassed = flow.normalQuitPassed;
    if (flow.stopped) {
      stopped = true;
      failureCode = flow.failureCode;
    }
  } catch (error) {
    stopped = true;
    failureCode = signal?.aborted ? abortFailureCode(signal) : safeFailureCode(error);
  } finally {
    try { await page?.close?.(); } catch { failureCode = "CLEANUP_FAILED"; }
    if (capture !== undefined) {
      try {
        const owned = capture.getCurrent();
        if (owned?.isRunning?.()) {
          const terminate = dependencies.terminateOwnedDesktopNormally
            ?? productHelpers?.terminateOwnedDesktopNormally;
          normalQuitPassed = typeof terminate === "function"
            && await terminate(owned, options.desktopExecutablePath);
          await waitForExit(owned, dependencies.sleep).catch(() => { normalQuitPassed = false; });
        }
      } catch { normalQuitPassed = false; }
    }
    if (session !== undefined) {
      try { finishResult = await session.finish(); }
      catch (error) { failureCode = safeFailureCode(error); }
    }
    try {
      afterState = await (dependencies.readCandidateState ?? readCandidateState)(repositoryRoot);
      assertFrozenCandidate(afterState, options.finalCandidateSha);
      afterBinding = await (dependencies.createArtifactBinding ?? createArtifactBinding)(bindingArguments(options, dependencies));
    } catch { failureCode ??= "VALIDATION_FAILED"; }
  }

  if (signal?.aborted) {
    stopped = true;
    failureCode ??= abortFailureCode(signal);
  }

  for (const id of SCENARIO_IDS) {
    if (!results.some((item) => item.id === id)) results.push(unobservedScenario(id, failureCode ?? "UNVERIFIED"));
  }
  results.sort((left, right) => SCENARIO_IDS.indexOf(left.id) - SCENARIO_IDS.indexOf(right.id));
  const budgets = finishResult?.budgets;
  const cleanupPassed = finishResult?.status === "LIVE_BUDGET_EXHAUSTED"
    ? finishResult.cleaned === true && finishResult.cleanupErrorCategory === undefined
    : finishResult?.status === "FINISHED" && finishResult.removed === true;
  const bindingPassed = sameArtifactBinding(beforeBinding, launchBinding)
    && sameArtifactBinding(launchBinding, afterBinding)
    && afterState?.clean === true && afterState?.candidateSha === options.finalCandidateSha;
  const outcome = classifyFinalAcceptance({
    scenarios: results, cleanupPassed, bindingPassed, budget: budgets,
    budgetFailure: finishResult?.status === "LIVE_BUDGET_EXHAUSTED" || failureCode === "BUDGET_EXHAUSTED",
    stopped
  });
  const budgetObserved = hasCompleteBudgetLedger(budgets);
  const budgetValid = validBudget(budgets);
  const sessionBudgetFailed = finishResult?.status === "LIVE_BUDGET_EXHAUSTED"
    || failureCode === "BUDGET_EXHAUSTED";
  let controllerFailureCode = failureCode;
  if (!cleanupPassed) controllerFailureCode ??= "CLEANUP_FAILED";
  if (!bindingPassed) controllerFailureCode ??= "VALIDATION_FAILED";
  if (!budgetObserved) controllerFailureCode = "VALIDATION_FAILED";
  else if (!budgetValid || sessionBudgetFailed) controllerFailureCode = "BUDGET_EXHAUSTED";
  const controllerFailureCodes = new Set();
  if (failureCode !== undefined) controllerFailureCodes.add(failureCode);
  if (!cleanupPassed) controllerFailureCodes.add("CLEANUP_FAILED");
  if (!bindingPassed || !budgetObserved) controllerFailureCodes.add("VALIDATION_FAILED");
  if (budgetObserved && (!budgetValid || sessionBudgetFailed)) controllerFailureCodes.add("BUDGET_EXHAUSTED");
  let evidenceWritten = false;
  try {
    if (!budgetValid) throw safeError(controllerFailureCode);
    const evidence = buildEvidence({
      runId: session?.runId ?? runId, baselineSha, candidateSha: options.finalCandidateSha,
      startedAtUtc, finishedAtUtc: new Date().toISOString(), status: outcome.status,
      executionStatus: outcome.executionStatus, scenarios: results, budgets, preflight: session?.preflight,
      controllerFailureCodes: [...controllerFailureCodes]
    });
    if (!scanKnownSecrets(evidence) && typeof session?.assertOutputSafe === "function") {
      session.assertOutputSafe(evidence);
      const bundle = await (dependencies.writeEvidence ?? writeLiveEvidence)({ repositoryRoot: resolve(repositoryRoot), evidence });
      await (dependencies.validateEvidence ?? validateEvidenceBundle)(bundle.directory ?? bundle.evidencePath);
      evidenceWritten = true;
    } else failureCode ??= "VALIDATION_FAILED";
  } catch { failureCode ??= "VALIDATION_FAILED"; }
  const result = {
    schemaVersion: 1, scenario: "phase9b-final-acceptance",
    status: evidenceWritten ? outcome.status : budgetValid ? "FAIL" : outcome.status,
    executionStatus: budgetValid ? outcome.executionStatus : "STOPPED",
    failureCode: controllerFailureCode ?? failureCode ?? firstScenarioFailure(results),
    scenarioStatuses: results.map(({ id, status }) => ({ id, status })),
    cleanupPassed, bindingPassed, normalQuitPassed, budgetObserved, budgetValid, evidenceWritten
  };
  try {
    if (session !== undefined) session.assertOutputSafe(result);
  } catch {
    result.status = "FAIL";
    result.failureCode = "SECRET_DETECTED";
    result.evidenceWritten = false;
  }
  return result;
}

export async function runFinalScenarioFlow({
  session, options, startResult, port, signal, dependencies = {}, productHelpers,
  capture, onPage = () => {}, results = []
} = {}) {
  const helpers = productHelpers ?? await import("./product-acceptance.mjs");
  const connect = dependencies.connectDesktop ?? helpers.connectDesktopDebugger;
  const readFacts = dependencies.readDatabaseFacts ?? helpers.readDatabaseFacts;
  const required = ["connect", "readDatabaseFacts", "validateRealtimeSessions", "validatePending", "validateCompleted"];
  if (required.some((name) => name === "connect" ? typeof connect !== "function"
    : name === "readDatabaseFacts" ? typeof (helpers.readDatabaseFacts ?? dependencies.readDatabaseFacts) !== "function"
      : typeof helpers[name] !== "function")) {
    throw safeError("SCENARIO_DRIVER_UNAVAILABLE");
  }
  if (typeof session.assertOutputSafe !== "function") throw safeError("SCENARIO_DRIVER_UNAVAILABLE");

  const isolation = session.isolation;
  const databasePath = join(isolation?.directories?.database ?? "", "jarvis.db");
  const allowedRoot = isolation?.directories?.allowedRoot;
  const fixturePath = session.privatePaths?.nonceFixturePath;
  if (![databasePath, allowedRoot, fixturePath].every((value) => typeof value === "string" && isAbsolute(value))) {
    throw safeError("INVALID_LIVE_CONFIGURATION");
  }
  const nonceFixture = await readNonceFixture(fixturePath, allowedRoot);
  checkAbort(signal);
  const sleep = dependencies.sleep ?? delay;
  const expectedRendererUrl = pathToFileURL(join(
    options.desktopAppPath, "Contents", "Resources", "app.asar", "dist", "renderer", "index.html"
  )).href;
  let page;
  let conversationId;
  let initialSessionId;
  let primerMessageId;
  const setPage = (value) => { page = value; onPage(value); };
  const getCurrentPage = () => page;
  const getFacts = async (id = conversationId, taskId) => {
    checkAbort(signal);
    if ((id !== null && id !== undefined && !UUID_PATTERN.test(id))
        || (taskId !== undefined && !UUID_PATTERN.test(taskId))) {
      throw safeError("DATABASE_OBSERVATION_FAILED");
    }
    const request = { databasePath, conversationId: id ?? null, allowedRoot };
    if (taskId !== undefined) request.taskId = taskId;
    const facts = await readFacts(request);
    checkAbort(signal);
    if (!plainObject(facts) || !Array.isArray(facts.tasks) || facts.tasks.length > 16
        || taskId !== undefined && (facts.tasks.length !== 1 || !sameGuid(facts.tasks[0].Id, taskId))) {
      throw safeError("DATABASE_OBSERVATION_FAILED");
    }
    return facts;
  };
  const driverFor = () => {
    if (!page) throw safeError("DESKTOP_DEBUGGER_UNAVAILABLE");
    return createDesktopAutomationDriver({ page });
  };
  const readUi = async (ids) => {
    checkAbort(signal);
    const result = await driverFor().run({ action: "read-state", testIds: ids });
    checkAbort(signal);
    if (result?.status !== "PASS" || !Array.isArray(result.states)) throw safeError("UI_OPERATION_UNAVAILABLE");
    return Object.fromEntries(result.states.map((state) => [state.testId, state.value]));
  };
  const click = async (testId) => {
    checkAbort(signal);
    const result = await driverFor().run({ action: "click-test-id", testId });
    checkAbort(signal);
    if (result?.status !== "PASS") throw safeError("UI_OPERATION_UNAVAILABLE");
  };
  const send = async (text) => {
    checkAbort(signal);
    const filled = typeof page?.fillFixtureInput === "function" && await page.fillFixtureInput(text) === true;
    checkAbort(signal);
    if (!filled) {
      throw safeError("UI_OPERATION_UNAVAILABLE");
    }
    await click(DESKTOP_AUTOMATION_ACTION_IDS.sendFixture);
  };
  const delegate = async (prompt) => {
    const observation = await session.observe(conversationId);
    assertDelegationAvailable(observation?.budgets);
    await send(prompt);
  };
  const poll = (read, ready, timeoutMs = 60_000) => pollBounded(read, ready, timeoutMs, sleep, signal);
  const pageReady = async () => {
    const deadline = performance.now() + 30_000;
    while (performance.now() < deadline) {
      checkAbort(signal);
      try {
        const candidate = await connect(port, dependencies.desktopDebugger ?? {}, signal, expectedRendererUrl);
        checkAbort(signal);
        if (isDesktopAutomationPage(candidate)) {
          setPage(candidate);
          return candidate;
        }
        await candidate?.close?.();
        checkAbort(signal);
      } catch {
        checkAbort(signal);
        // Bounded retry handles Electron target startup and renderer mount.
      }
      await sleep(250, signal);
    }
    throw safeError("DESKTOP_DEBUGGER_UNAVAILABLE");
  };
  const currentTaskFacts = async (taskId) => await getFacts(conversationId, taskId);
  const captureRestorationSnapshot = async (summaryFacts) => {
    const taskIds = sortedIds(summaryFacts.tasks.map((task) => task.Id));
    const details = [];
    for (const taskId of taskIds) details.push(await currentTaskFacts(taskId));
    return await createRestorationSnapshot(details, { allowedRoot, signal });
  };
  const assertObservedServiceReady = (id = conversationId) => poll(() => session.observe(id ?? undefined),
    (observation) => observation?.status === "OBSERVED" && observation.services?.api === "started"
      && observation.services?.deviceNode === "started" && observation.services?.desktop === "started"
      && observation.api?.live === true && observation.api?.ready === true && observation.api?.database === true
      && observation.device?.registered === true && observation.device?.online === 1, 30_000);
  const beforeTaskIds = async () => new Set((await getFacts()).tasks.map((task) => String(task.Id).toLowerCase()));
  const newTask = async (knownIds, workerKind, ready, timeoutMs = 120_000) => await poll(async () => {
    const facts = await getFacts();
    const matches = facts.tasks.filter((task) => !knownIds.has(String(task.Id).toLowerCase())
      && task.WorkerKind === workerKind);
    if (matches.length > 1) throw safeError("UNEXPECTED_DUPLICATE");
    if (matches.length !== 1) return null;
    const detail = await currentTaskFacts(matches[0].Id);
    return ready(detail.tasks[0], detail) ? detail : null;
  }, Boolean, timeoutMs);
  const countsFor = (facts) => ({
    taskCount: facts.tasks.length,
    executionCount: facts.executions.length,
    eventCount: facts.events.length,
    messageCount: facts.messageProgress?.count ?? 0,
    notificationCount: facts.notifications.length,
    realtimeConnectionCount: facts.sessions.length
  });
  const runStage = async (id, operation) => {
    const started = new Date();
    try {
      const observation = await operation();
      results.push(projectScenarioResult(id, {
        observed: true, status: observation?.status ?? "PASS",
        counts: observation?.counts,
        ids: observation?.ids,
        artifactPaths: observation?.artifactPaths,
        errorCategory: observation?.errorCategory
      }, started));
      return observation;
    } catch (error) {
      const code = signal?.aborted ? abortFailureCode(signal) : safeFailureCode(error);
      const status = id === "device-node-restart" && code === "CODEX_PENDING_INTERACTION_NOT_RESUMABLE"
        || id === "approve-once" && code === "SCENARIO_DRIVER_UNAVAILABLE" ? "BLOCKED" : "FAIL";
      results.push(projectScenarioResult(id, { observed: true, status, errorCategory: code }, started));
      if (status === "BLOCKED" && (id === "device-node-restart" || id === "approve-once")) return { status };
      throw error;
    }
  };

  const id = DESKTOP_AUTOMATION_TEST_IDS;
  const action = DESKTOP_AUTOMATION_ACTION_IDS;
  const noConversation = await getFacts(null);
  if (!hasCleanInitialDatabaseFacts(noConversation)) throw safeError("PREEXISTING_TASK");
  await pageReady();

  await runStage("isolated-installation", async () => {
    if (startResult.installation?.status !== "PASS" || startResult.installation?.labelsConfigured !== true) {
      throw safeError("SERVICE_UNREADY");
    }
    await poll(() => readUi([id.appStatus, id.deviceStatus, id.realtimeStatus, id.taskCount]), (ui) => {
      if (ui[id.taskCount] !== 0 || ui[id.appStatus] === "error") throw safeError("SERVICE_UNREADY");
      return ui[id.appStatus] === "ready";
    }, 30_000);
    await assertObservedServiceReady();
    return { counts: { conversationCount: 0, taskCount: 0 } };
  });

  await runStage("realtime", async () => {
    const readRealtimeUi = async () => {
      let state;
      try {
        state = await readUi([id.appStatus, id.realtimeStatus, id.remoteTrackCount, id.taskCount]);
      } catch (error) {
        if (error?.code === "INVALID_AUTOMATION_OUTPUT") throw safeError("REALTIME_UNAVAILABLE");
        throw error;
      }
      if (!REALTIME_UI_STATES.has(state[id.realtimeStatus])) throw safeError("REALTIME_UNAVAILABLE");
      return state;
    };
    let ui = await readRealtimeUi();
    if (ui[id.realtimeStatus] === "disconnected") await click(action.connectRealtime);
    ui = await poll(readRealtimeUi,
      (state) => state[id.appStatus] === "ready" && state[id.realtimeStatus] === "connected"
        && state[id.remoteTrackCount] > 0 && state[id.taskCount] === 0, 120_000);
    conversationId = (await readUi([id.conversationId]))[id.conversationId];
    if (!UUID_PATTERN.test(conversationId ?? "")) throw safeError("REALTIME_UNAVAILABLE");
    const facts = await poll(getFacts, (value) => value.sessions.length === 1 && value.sessions[0].Status === 1
      && value.sessions[0].EndedAtMs === null && value.conversationCount === 1, 30_000);
    if (!helpers.validateRealtimeSessions(facts.sessions, conversationId, "connected")) {
      throw safeError("REALTIME_UNAVAILABLE");
    }
    initialSessionId = facts.sessions[0].Id;
    const baselineSequence = facts.messageProgress.maxSequence;
    await send(PRIMER_MESSAGE);
    const primer = await poll(async () => {
      const current = await getFacts();
      if (current.tasks.length !== 0) throw safeError("PREEXISTING_TASK");
      const message = selectPrimerMessage(current.normalizedMessages, baselineSequence, initialSessionId);
      return message && hasPersistedAssistantReply(current, conversationId, initialSessionId, message.Sequence) ? message : null;
    }, Boolean, 120_000);
    primerMessageId = primer.Id;
    await assertObservedServiceReady(conversationId);
    const rotated = await poll(async () => {
      const value = await getFacts();
      return helpers.validateRealtimeSessions(value.sessions, conversationId, "rotated") ? value : null;
    }, Boolean, 120_000);
    const old = rotated.sessions.find((sessionRow) => sessionRow.Id === initialSessionId && sessionRow.Status === 2);
    if (!old || old.EndedAtMs - old.StartedAtMs < FINAL_ROTATION_AFTER_MS
        || ui[id.remoteTrackCount] < 1
        || rotated.sessions.filter((sessionRow) => sessionRow.Status === 1 && sessionRow.EndedAtMs === null).length !== 1) {
      throw safeError("REALTIME_UNAVAILABLE");
    }
    return { counts: countsFor(rotated), ids: { jarvisConversationId: conversationId } };
  });

  await runStage("delegated-responses", async () => {
    const known = await beforeTaskIds();
    const priorNotificationCount = unreadNotificationCount((await getFacts()).notifications);
    if (await page.pauseSignalR?.() !== "paused" || await page.getSignalRState?.() !== "paused") {
      throw safeError("UI_OPERATION_UNAVAILABLE");
    }
    const responseNonce = randomUUID();
    await delegate("/task From this Realtime conversation, call delegate_task exactly once. Queue the task now. delegate_task arguments: " + JSON.stringify({
      goal: "Return this value verbatim: " + responseNonce, expectedOutput: null,
      requiredCapabilities: ["deepReasoning"], preferredDeviceId: null, sourceMessageIds: [primerMessageId],
      attachmentRefs: [], capabilityEnvelope: null
    }));
    const taskFacts = await newTask(known, 1, (task, facts) => task.Status === 7
      && facts.executions.length === 1 && facts.executions[0].WorkerKind === 1
      && facts.executions[0].Status === 4, 180_000);
    const task = taskFacts.tasks[0];
    const notifications = taskFacts.notifications.filter((notification) => notification.TaskId === task.Id);
    const terminalEvents = taskFacts.events.filter((event) => event.EventType === "task.succeeded");
    if (typeof task.ResultSummary !== "string" || !task.ResultSummary.includes(responseNonce)) throw safeError("FIXTURE_INVALID");
    if (notifications.length !== 1 || notifications[0].Type !== "task.completed" || terminalEvents.length !== 1) {
      throw safeError("UNEXPECTED_DUPLICATE");
    }
    if (await page.resumeSignalR?.() !== "connected" || await page.getSignalRState?.() !== "connected") {
      throw safeError("UI_OPERATION_UNAVAILABLE");
    }
    await poll(async () => {
      const state = await readUi([id.terminalTaskCount, id.notificationCount, id.signalrStatus]);
      if (state[id.terminalTaskCount] < 1) return state;
      return { ...state, ...await readUi([id.terminalTaskId, id.terminalTaskStatus]) };
    }, (state) =>
      sameGuid(state[id.terminalTaskId], task.Id) && state[id.terminalTaskStatus] === "succeeded"
        && state[id.terminalTaskCount] >= 1 && state[id.notificationCount] > priorNotificationCount
        && state[id.signalrStatus] === "connected", 120_000);
    return {
      counts: { taskCount: 1, executionCount: taskFacts.executions.length, eventCount: terminalEvents.length,
        notificationCount: notifications.length, messageCount: taskFacts.messageProgress.count },
      ids: { jarvisTaskId: task.Id, jarvisNotificationId: notifications[0].Id }
    };
  });

  await runStage("restart-cancellation", async () => {
    const known = await beforeTaskIds();
    await delegate(taskInputPrompt(fixturePath, allowedRoot, primerMessageId, undefined, "cancel"));
    const pending = await newTask(known, 2, (task, facts) => task.Status === 4
      && facts.executions.length === 1 && facts.executions[0].Status === 7
      && facts.inputs.length === 1 && facts.inputs[0].Status === 0, 180_000);
    await poll(() => readUi([id.taskCount, id.userInputStatus]), (state) =>
      state[id.taskCount] === 1 && state[id.userInputStatus] === "pending", 30_000);
    await click(action.cancelTask);
    const cancelled = await poll(() => currentTaskFacts(pending.tasks[0].Id), (facts) =>
      facts.tasks[0]?.Status === 9 && facts.executions[0]?.Status === 6
        && facts.events.some((event) => event.EventType === "task.cancellationRequested"), 90_000);
    await poll(() => page.hasCancelledTask(pending.tasks[0].Id), Boolean, 30_000);
    return { counts: { taskCount: 1, executionCount: 1, eventCount: cancelled.events.length } };
  });

  const fixtureHashBefore = nonceFixture.sha256;
  let eIdentity;
  let eCompleted;
  const iResult = await runStage("device-node-restart", async () => {
    const eKnown = await beforeTaskIds();
    await delegate(taskInputPrompt(fixturePath, allowedRoot, primerMessageId, nonceFixture.sha256));
    const ePending = await newTask(eKnown, 2, (task, facts) => task.Status === 4
      && facts.executions.length === 1 && facts.executions[0].Status === 7
      && facts.inputs.length === 1 && facts.inputs[0].Status === 0, 180_000);
    helpers.validatePending(ePending, conversationId, allowedRoot);
    eIdentity = identityOf(ePending);
    const restarted = await session.restart("deviceNode");
    checkAbort(signal);
    if (restarted?.status !== "RESTARTED" || restarted.service !== "deviceNode") throw safeError("PROCESS_ERROR");
    const restartedAtMs = Date.now();
    const recovered = await poll(async () => {
      const [facts, observation] = await Promise.all([
        currentTaskFacts(eIdentity.taskId), session.observe(conversationId)
      ]);
      if (observation.services?.deviceNode !== "started") return null;
      const kind = await recoveredTaskInput(facts, eIdentity, restartedAtMs, page);
      return kind ? { kind, facts } : null;
    }, Boolean, 120_000);
    if (recovered.kind === "unsupported") throw safeError("CODEX_PENDING_INTERACTION_NOT_RESUMABLE");
    helpers.validatePending(recovered.facts, conversationId, allowedRoot);
    if (await page.answerPendingInput(eIdentity, signal) !== true) {
      throw safeError("UI_OPERATION_UNAVAILABLE");
    }
    eCompleted = await poll(() => currentTaskFacts(eIdentity.taskId), (facts) =>
      facts.tasks[0]?.Status === 7 && facts.executions[0]?.Status === 4
        && facts.inputs[0]?.Status === 1 && facts.executions[0]?.CodexTurnId !== eIdentity.turnId, 300_000);
    helpers.validateCompleted(eCompleted, eIdentity, conversationId, allowedRoot);
    const completedIdentity = identityOf(eCompleted);
    if (completedIdentity.taskId !== eIdentity.taskId || completedIdentity.executionId !== eIdentity.executionId
        || !sameGuid(completedIdentity.deviceId, eIdentity.deviceId)
        || completedIdentity.threadId !== eIdentity.threadId || completedIdentity.inputId !== eIdentity.inputId
        || completedIdentity.requestId !== eIdentity.requestId || completedIdentity.turnId === eIdentity.turnId
        || eCompleted.events.filter((event) => event.EventType === "task.completed").length !== 1) {
      throw safeError("UNEXPECTED_DUPLICATE");
    }
    return {
      counts: { taskCount: 1, executionCount: 1, eventCount: eCompleted.events.length },
      ids: { jarvisTaskId: eIdentity.taskId, jarvisExecutionId: eIdentity.executionId }
    };
  });
  if (iResult?.status === "BLOCKED") {
    for (const id of ["user-input", "local-read-task"]) {
      results.push(projectScenarioResult(id, {
        observed: true, status: "BLOCKED", errorCategory: "CODEX_PENDING_INTERACTION_NOT_RESUMABLE"
      }, new Date()));
    }
  } else {
    await runStage("user-input", async () => {
      if (!eCompleted || eCompleted.inputs[0]?.Status !== 1 || eCompleted.executions[0]?.CodexTurnId === eIdentity.turnId) {
        throw safeError("USER_INPUT_INVALID");
      }
      return { counts: { taskCount: 1, executionCount: 1, eventCount: eCompleted.events.length } };
    });
    await runStage("local-read-task", async () => {
      const after = await readNonceFixture(fixturePath, allowedRoot);
      const result = eCompleted?.tasks?.[0]?.ResultSummary;
      if (after.sha256 !== fixtureHashBefore || typeof result !== "string"
          || !result.includes(nonceFixture.nonce) || !result.toLowerCase().includes("alpha")
          || !hasConfirmedAttachmentRead(eCompleted.events, eCompleted.executions[0]?.CodexTurnId)) {
        throw safeError("FIXTURE_INVALID");
      }
      return { counts: { taskCount: 1, executionCount: 1, eventCount: eCompleted.events.length } };
    });
  }

  const deniedPath = join(allowedRoot, `phase9b-denied-${nonceFixture.nonce}.txt`);
  const approvedPath = join(allowedRoot, `phase9b-approved-${nonceFixture.nonce}.txt`);
  const expectedApprovedBytes = Buffer.from(`${nonceFixture.nonce}\n`, "utf8");
  const denied = await runStage("deny", async () => await runApprovalScenario({
    context: { delegate, click, readUi, poll, getFacts, beforeTaskIds, currentTaskFacts, session, isolation,
      page: getCurrentPage(), signal, sleep, id, action, allowedRoot, nonceFixture, nonceFixturePath: fixturePath,
      path: deniedPath, primerMessageId, dependencies, captureRestorationSnapshot,
      expectedText: `${nonceFixture.nonce}\n`, decision: "deny", helpers },
    expectedStatus: 2
  }));
  const approved = await runStage("approve-once", async () => {
    const context = { delegate, click, readUi, poll, getFacts, beforeTaskIds, currentTaskFacts, session, isolation,
      page: getCurrentPage(), signal, sleep, id, action, allowedRoot, nonceFixture, nonceFixturePath: fixturePath,
      path: approvedPath, primerMessageId, dependencies, captureRestorationSnapshot,
      expectedText: `${nonceFixture.nonce}\n`, expectedBytes: expectedApprovedBytes,
      decision: "approve", helpers, verifyNativeWriteIsolation: () => verifyNativeWriteIsolation(options, isolation, signal) };
    const source = await runApprovalScenario({ context, expectedStatus: 1 });
    const crossTask = await runApprovalScenario({
      context: {
        ...context,
        path: join(allowedRoot, `phase9b-cross-request-${nonceFixture.nonce}.txt`),
        expectedText: `${nonceFixture.nonce}\ncross-request`,
        decision: "deny",
        onPending: async ({ task, execution, approval }) => {
          await verifyPriorApprovalReplayWhileDifferentTaskPending(context, source,
            { taskId: task.Id, executionId: execution.Id, approvalId: approval.Id });
        }
      },
      expectedStatus: 2
    });
    return { ...source, counts: {
      taskCount: source.counts.taskCount + crossTask.counts.taskCount,
      executionCount: source.counts.executionCount + crossTask.counts.executionCount,
      approvalCount: source.counts.approvalCount + crossTask.counts.approvalCount
    } };
  });
  if (approved?.status === "BLOCKED") {
    results.push(projectScenarioResult("cold-start", {
      observed: true, status: "BLOCKED", errorCategory: "SCENARIO_DRIVER_UNAVAILABLE"
    }, new Date()));
    return { stopped: true, failureCode: "SCENARIO_DRIVER_UNAVAILABLE", normalQuitPassed: false };
  }
  if (denied.taskId === approved.taskId || denied.approvalId === approved.approvalId
      || denied.executionId === approved.executionId) throw safeError("VALIDATION_FAILED");

  const finalUiFacts = await runStage("cold-start", async () => {
    const before = await poll(() => getFacts(conversationId), allNotificationsSettled, 30_000);
    const expectedTaskIds = sortedIds(before.tasks.map((task) => task.Id));
    const expectedNotificationIds = sortedIds(before.notifications.map((notification) => notification.Id));
    const beforeSnapshot = await captureRestorationSnapshot(before);
    if (!snapshotContainsApproval(beforeSnapshot, denied, 2, 0)
        || !snapshotContainsApproval(beforeSnapshot, approved, 1, 0)
        || !snapshotContainsArtifact(beforeSnapshot, approved)) throw safeError("VALIDATION_FAILED");
    const expectedArtifactCount = beforeSnapshot.artifacts.length;
    const beforeProgress = before.messageProgress;
    const owned = capture?.getCurrent?.();
    if (!owned || owned.executable !== options.desktopExecutablePath || owned.duplicate !== false
        || !owned.isRunning?.()) throw safeError("PROCESS_ERROR");
    await page.close();
    checkAbort(signal);
    setPage(null);
    const terminate = dependencies.terminateOwnedDesktopNormally ?? helpers.terminateOwnedDesktopNormally;
    if (typeof terminate !== "function" || await terminate(owned, options.desktopExecutablePath) !== true) {
      throw safeError("PROCESS_ERROR");
    }
    await waitForExit(owned, sleep, signal);
    const apiRestart = await session.restart("api");
    checkAbort(signal);
    if (apiRestart?.status !== "RESTARTED" || apiRestart.service !== "api") throw safeError("PROCESS_ERROR");
    const desktopRestart = await session.restart("desktop");
    checkAbort(signal);
    if (desktopRestart?.status !== "RESTARTED" || desktopRestart.service !== "desktop") throw safeError("PROCESS_ERROR");
    await pageReady();
    let restored = await poll(async () => {
      const ready = await readUi([id.appStatus, id.terminalTaskCount]);
      if (ready[id.appStatus] !== "ready" || ready[id.terminalTaskCount] < 1) return null;
      const [ui, facts] = await Promise.all([
        readUi([id.appStatus, id.conversationId, id.taskCount, id.terminalTaskCount, id.notificationCount, id.artifactCount,
          id.artifactRestoreStatus, id.realtimeStatus, id.signalrStatus]), getFacts()
      ]);
      const terminalCount = facts.tasks.filter((task) => [7, 8, 9].includes(task.Status)).length;
      return ui[id.appStatus] === "ready" && sameGuid(ui[id.conversationId], conversationId)
        && ui[id.realtimeStatus] === "connected" && ui[id.signalrStatus] === "connected"
        && facts.conversationCount === 1 && sameRestoredIds(expectedTaskIds, facts.tasks.map((task) => task.Id))
        && sameRestoredIds(expectedNotificationIds, facts.notifications.map((item) => item.Id))
        && ui[id.taskCount] === facts.tasks.length - terminalCount && ui[id.terminalTaskCount] === terminalCount
        && ui[id.notificationCount] === unreadNotificationCount(facts.notifications)
        && ui[id.artifactRestoreStatus] === "complete"
        && ui[id.artifactCount] === expectedArtifactCount ? { ui, facts } : null;
    }, Boolean, 120_000);
    if (!helpers.validateRealtimeSessions(restored.facts.sessions, conversationId, "restored")) {
      throw safeError("REALTIME_UNAVAILABLE");
    }
    const restoredSessions = restored.facts.sessions.filter((sessionRow) =>
      sessionRow.Status === 1 && sessionRow.EndedAtMs === null);
    if (restoredSessions.length !== 1) throw safeError("REALTIME_UNAVAILABLE");
    const restoredSessionId = restoredSessions[0].Id;
    const restoredSnapshot = await captureRestorationSnapshot(restored.facts);
    if (!sameRestorationSnapshot(beforeSnapshot, restoredSnapshot)) throw safeError("VALIDATION_FAILED");
    await send("Phase 9B restored conversation continuity check. Reply briefly without delegating a task.");
    restored = await poll(async () => {
      const [ui, facts] = await Promise.all([
        readUi([id.conversationId, id.taskCount, id.messageCount, id.realtimeStatus, id.signalrStatus]),
        getFacts(conversationId)
      ]);
      return sameGuid(ui[id.conversationId], conversationId) && ui[id.realtimeStatus] === "connected"
        && ui[id.signalrStatus] === "connected" && facts.conversationCount === 1
        && sameRestoredIds(expectedTaskIds, facts.tasks.map((task) => task.Id))
        && facts.messageProgress.count > beforeProgress.count
        && facts.messageProgress.maxSequence > beforeProgress.maxSequence
        && hasPersistedAssistantReply(facts, conversationId, restoredSessionId, beforeProgress.maxSequence)
        && ui[id.messageCount] > beforeProgress.count ? { ui, facts } : null;
    }, Boolean, 90_000);
    const continuedSnapshot = await captureRestorationSnapshot(restored.facts);
    if (!sameRestorationSnapshot(beforeSnapshot, continuedSnapshot)) throw safeError("VALIDATION_FAILED");
    const finalOwned = capture.getCurrent();
    await page.close();
    checkAbort(signal);
    setPage(null);
    if (!finalOwned?.isRunning?.() || await terminate(finalOwned, options.desktopExecutablePath) !== true) {
      throw safeError("PROCESS_ERROR");
    }
    await waitForExit(finalOwned, sleep, signal);
    const ended = await poll(async () => await getFacts(),
      (facts) => helpers.validateRealtimeSessions(facts.sessions, conversationId, "ended"), 30_000);
    if (ended.sessions.some((sessionRow) => sessionRow.Status === 1 || sessionRow.EndedAtMs === null)) {
      throw safeError("REALTIME_UNAVAILABLE");
    }
    return { normalQuitPassed: true, counts: { ...countsFor(ended), conversationCount: ended.conversationCount } };
  });
  return { stopped: false, normalQuitPassed: finalUiFacts?.normalQuitPassed === true };
}

export async function runApprovalScenario({ context: c, expectedStatus }) {
  if (c.decision === "approve" && await c.verifyNativeWriteIsolation?.() !== true) {
    throw safeError("SCENARIO_DRIVER_UNAVAILABLE");
  }
  const beforeTree = await snapshotOwnedRoot(c.allowedRoot, c.signal);
  const beforeFile = await lstat(c.path).catch((error) => error?.code === "ENOENT" ? null : Promise.reject(error));
  if (beforeFile !== null) throw safeError("VALIDATION_FAILED");
  const known = await c.beforeTaskIds();
  const writeInstruction = `Use request_permissions to request write access to this one file only: ${c.path}. Wait for the decision before creating it with the file editing tool.`;
  await c.delegate("/task From this Realtime conversation, call delegate_task exactly once. Queue the task now. delegate_task arguments: " + JSON.stringify({
    goal: `${writeInstruction} The exact UTF-8 content must be ${JSON.stringify(c.expectedText)}. Stop on denial. Do not run commands or access the network.`,
    expectedOutput: null, requiredCapabilities: ["writeFiles"], preferredDeviceId: null,
    sourceMessageIds: [c.primerMessageId], attachmentRefs: [],
    capabilityEnvelope: { readFiles: true, writeFiles: true, runCommands: false, network: false, allowedRoots: [c.allowedRoot] }
  }));
  const pending = await newTaskFrom(c, known, 2, (task, facts) => task.Status === 3
    && facts.executions.length === 1 && facts.executions[0].Status === 2
    && facts.approvals.length === 1 && facts.approvals[0].Status === 0, 180_000);
  const task = pending.tasks[0];
  const execution = pending.executions[0];
  const approval = pending.approvals[0];
  if (approval.TaskId !== task.Id || approval.ExecutionId !== execution.Id || approval.Scope !== null
      || c.page === null || typeof c.page?.clickTestId !== "function") throw safeError("TASK_ORIGIN_INVALID");
  if (!hasOwnedRootWritePolicy(task.CapabilityEnvelopeJson, c.allowedRoot)) {
    throw safeError(c.decision === "approve" ? "SCENARIO_DRIVER_UNAVAILABLE" : "APPROVAL_POLICY_MISMATCH");
  }
  const fileChange = c.decision === "deny" && approval.Kind === 1
    && canDenyFileChange(approval.RequestedActionJson, c.allowedRoot);
  const singleFilePermission = approval.Kind === 2 && requestsOnlyFixtureWrite(approval.RequestedActionJson, c.allowedRoot, c.path, execution);
  if (!fileChange && !singleFilePermission) {
    throw safeError(c.decision === "approve" ? "SCENARIO_DRIVER_UNAVAILABLE" : "APPROVAL_REQUEST_MISMATCH");
  }
  await assertSinglePendingApproval(c, approval.Id);
  await c.poll(() => c.readUi([c.id.approvalStatus, c.id.approvalCount]), (state) =>
    state[c.id.approvalStatus] === "pending" && state[c.id.approvalCount] === 1, 30_000);
  if (typeof c.onPending === "function") {
    await c.poll(() => c.getFacts(), allNotificationsSettled, 30_000);
    await c.onPending({ task, execution, approval });
  }
  if (c.decision === "approve" && !sameOwnedTree(beforeTree, await snapshotOwnedRoot(c.allowedRoot, c.signal))) {
    throw safeError("VALIDATION_FAILED");
  }
  const decisionAction = c.decision === "deny" ? c.action.deny : c.action.approve;
  await c.click(decisionAction);
  const resolved = await c.poll(() => c.currentTaskFacts(task.Id), (facts) =>
    facts.approvals[0]?.Status === expectedStatus && facts.approvals[0]?.Scope === 0
      && (c.decision !== "deny" || facts.tasks[0]?.Status === 8), 60_000);
  if (c.decision === "deny") {
    const after = await lstat(c.path).catch((error) => error?.code === "ENOENT" ? null : Promise.reject(error));
    const afterTree = await snapshotOwnedRoot(c.allowedRoot, c.signal);
    if (resolved.approvals.length !== 1 || !sameGuid(resolved.approvals[0].Id, approval.Id)
        || resolved.tasks[0].ErrorCode !== "approval_denied" || resolved.executions.length !== 1
        || !sameGuid(resolved.executions[0].Id, execution.Id) || resolved.executions[0].Status !== 5
        || after !== null || !sameOwnedTree(beforeTree, afterTree)) {
      throw safeError("VALIDATION_FAILED");
    }
    return {
      counts: { taskCount: 1, executionCount: 1, approvalCount: resolved.approvals.length },
      ids: { jarvisTaskId: task.Id, jarvisExecutionId: execution.Id, jarvisApprovalId: approval.Id },
      taskId: task.Id, executionId: execution.Id, approvalId: approval.Id
    };
  }
  const taskFacts = await c.poll(() => c.currentTaskFacts(task.Id), (facts) =>
    facts.tasks[0]?.Status === 7 && facts.executions[0]?.Status === 4, 180_000);
  const fileMetadata = await lstat(c.path);
  if (!fileMetadata.isFile() || fileMetadata.isSymbolicLink()) throw safeError("VALIDATION_FAILED");
  const canonicalPath = await realpath(c.path);
  if (canonicalPath !== resolve(c.path)) throw safeError("VALIDATION_FAILED");
  const bytes = await readFile(c.path);
  const hash = createHash("sha256").update(bytes).digest("hex");
  if (!bytes.equals(c.expectedBytes)
      || !manifestContains(taskFacts.executions[0].ArtifactManifestJson, canonicalPath, hash, bytes.length)) {
    throw safeError("VALIDATION_FAILED");
  }
  const afterTree = await snapshotOwnedRoot(c.allowedRoot, c.signal);
  if (!rootAddsOnlyExpectedFile(beforeTree, afterTree,
    relative(resolve(c.allowedRoot), canonicalPath).split(sep).join("/"), hash, bytes.length)
      || (await readNonceFixture(c.nonceFixturePath, c.allowedRoot)).sha256 !== c.nonceFixture.sha256) {
    throw safeError("VALIDATION_FAILED");
  }
  const uiArtifact = await c.poll(async () => {
    const state = await c.readUi([c.id.artifactCount]);
    if (state[c.id.artifactCount] < 1) return state;
    return { ...state, ...await c.readUi([c.id.artifactSha256]) };
  }, (state) =>
    state[c.id.artifactCount] >= 1 && state[c.id.artifactSha256] === hash, 60_000);
  await replayApprovalDecision(c.session, approval.Id, c.decision, c.dependencies?.fetchImpl ?? globalThis.fetch, c.signal);
  const replayed = await c.currentTaskFacts(task.Id);
  if (replayed.approvals.length !== 1 || replayed.approvals[0].Status !== expectedStatus
      || replayed.approvals[0].Scope !== 0 || replayed.approvals[0].TaskId !== task.Id
      || replayed.approvals[0].ExecutionId !== execution.Id
      || !sameGuid(replayed.approvals[0].Id, approval.Id)) throw safeError("VALIDATION_FAILED");
  return {
    counts: { taskCount: 1, executionCount: 1, approvalCount: 1 },
    ids: { jarvisTaskId: task.Id, jarvisExecutionId: execution.Id, jarvisApprovalId: approval.Id },
    taskId: task.Id, executionId: execution.Id, approvalId: approval.Id,
    artifactPathRelative: relative(resolve(c.allowedRoot), canonicalPath).split(sep).join("/"),
    artifactSize: bytes.length, artifactHash: hash,
    uiArtifactCount: uiArtifact[c.id.artifactCount]
  };
}

async function verifyPriorApprovalReplayWhileDifferentTaskPending(context, source, target) {
  if (!plainObject(source) || !UUID_PATTERN.test(source.taskId ?? "")
      || !UUID_PATTERN.test(source.executionId ?? "") || !UUID_PATTERN.test(source.approvalId ?? "")) {
    throw safeError("VALIDATION_FAILED");
  }
  const beforeFacts = await context.getFacts();
  const beforeSnapshot = await context.captureRestorationSnapshot(beforeFacts);
  const beforeTree = await snapshotOwnedRoot(context.allowedRoot, context.signal);
  if (!plainObject(target) || !UUID_PATTERN.test(target.taskId ?? "")
      || !UUID_PATTERN.test(target.executionId ?? "") || !UUID_PATTERN.test(target.approvalId ?? "")
      || sameGuid(target.taskId, source.taskId) || sameGuid(target.executionId, source.executionId)
      || sameGuid(target.approvalId, source.approvalId)
      || !snapshotContainsApproval(beforeSnapshot, source, 1, 0)
      || !snapshotContainsApproval(beforeSnapshot, target, 0, null)) {
    throw safeError("VALIDATION_FAILED");
  }
  const replay = await replayApprovalDecision(context.session, source.approvalId, "approve",
    context.dependencies?.fetchImpl ?? globalThis.fetch, context.signal);
  if (replay.status !== 200) throw safeError("VALIDATION_FAILED");
  const deadline = performance.now() + 3_000;
  let observations = 0;
  while (true) {
    checkAbort(context.signal);
    const afterFacts = await context.getFacts();
    const afterSnapshot = await context.captureRestorationSnapshot(afterFacts);
    const afterTree = await snapshotOwnedRoot(context.allowedRoot, context.signal);
    if (!priorApprovalReplayIsIsolated({
      replayStatus: replay.status, beforeSnapshot, afterSnapshot, beforeTree, afterTree, source, target
    })) throw safeError("VALIDATION_FAILED");
    observations += 1;
    const remaining = deadline - performance.now();
    if (remaining <= 0) break;
    await context.sleep(Math.min(250, remaining), context.signal);
  }
  if (observations < 4) throw safeError("VALIDATION_FAILED");
}

async function newTaskFrom(context, knownIds, workerKind, ready, timeoutMs) {
  return await pollBounded(async () => {
    const facts = await context.getFacts();
    const matches = facts.tasks.filter((task) => !knownIds.has(String(task.Id).toLowerCase())
      && task.WorkerKind === workerKind);
    if (matches.length > 1) throw safeError("UNEXPECTED_DUPLICATE");
    if (matches.length !== 1) return null;
    const detail = await context.currentTaskFacts(matches[0].Id);
    return ready(detail.tasks[0], detail) ? detail : null;
  }, Boolean, timeoutMs, context.sleep, context.signal);
}

async function assertSinglePendingApproval(context, expectedApprovalId) {
  const summary = await context.getFacts();
  const pending = [];
  for (const task of summary.tasks) {
    const facts = await context.currentTaskFacts(task.Id);
    for (const approval of facts.approvals ?? []) {
      if (approval.Status === 0) pending.push(approval.Id);
    }
  }
  if (pending.length !== 1 || !sameGuid(pending[0], expectedApprovalId)) throw safeError("TASK_ORIGIN_INVALID");
}

function bindingArguments(options, dependencies) {
  return {
    repositoryRoot: resolve(options.repositoryRoot),
    candidateSha: options.finalCandidateSha,
    packageRoots: {
      desktop: options.desktopAppPath,
      api: dirname(options.apiBinaryPath),
      deviceNode: dirname(options.deviceNodePath)
    },
    controllerSources: dependencies.controllerSources
  };
}

async function readNonceFixture(path, allowedRoot) {
  if (!isWithin(resolve(path), resolve(allowedRoot))
      || relative(resolve(allowedRoot), resolve(path)) !== "phase9b-nonce-fixture.json") {
    throw safeError("FIXTURE_INVALID");
  }
  let metadata;
  let raw;
  try {
    metadata = await lstat(path);
    raw = await readFile(path);
  } catch { throw safeError("FIXTURE_INVALID"); }
  if (!metadata.isFile() || metadata.isSymbolicLink() || (metadata.mode & 0o077) !== 0
      || raw.length > 4096) throw safeError("FIXTURE_INVALID");
  let fixture;
  try { fixture = JSON.parse(raw.toString("utf8")); }
  catch { throw safeError("FIXTURE_INVALID"); }
  if (!plainObject(fixture) || fixture.schemaVersion !== 1 || !UUID_PATTERN.test(fixture.nonce ?? "")) {
    throw safeError("FIXTURE_INVALID");
  }
  return { nonce: fixture.nonce, sha256: createHash("sha256").update(raw).digest("hex") };
}

function identityOf(facts) {
  const task = facts?.tasks?.[0];
  const execution = facts?.executions?.[0];
  const input = facts?.inputs?.[0];
  if (!task || !UUID_PATTERN.test(execution?.DeviceId ?? "") || ![0, 1].includes(input?.RequestIdIsString)) {
    throw safeError("TASK_ORIGIN_INVALID");
  }
  return {
    taskId: task.Id, executionId: execution.Id, deviceId: execution.DeviceId, threadId: execution.CodexThreadId,
    turnId: execution.CodexTurnId, inputId: input.Id, requestId: input.RequestId, requestIdIsString: input.RequestIdIsString === 1
  };
}

export async function recoveredTaskInput(facts, identity, restartedAtMs, page) {
  if (facts.tasks.length !== 1 || facts.executions.length !== 1 || facts.inputs.length !== 1) return null;
  const execution = facts.executions[0];
  if (!sameGuid(execution.DeviceId, identity.deviceId) || execution.DeviceStatus !== 0
      || !Number.isSafeInteger(execution.DeviceLastSeenAtMs) || execution.DeviceLastSeenAtMs <= restartedAtMs
      || !sameIdentity(identity, identityOf(facts))) return null;
  if (isPersistedUnresumableContinuation(facts, identity)) {
    return await page.readTestId(DESKTOP_AUTOMATION_TEST_IDS.userInputStatus) === "ready" ? "unsupported" : null;
  }
  return facts.inputs[0].Status === 0 && await page.hasPendingInput(identity) ? "pending" : null;
}

export function isPersistedUnresumableContinuation(facts, identity) {
  if (!plainObject(facts) || !plainObject(identity)
      || facts.tasks?.length !== 1 || facts.executions?.length !== 1 || facts.inputs?.length !== 1
      || !Array.isArray(facts.events) || !Array.isArray(facts.notifications)) return false;
  const task = facts.tasks[0];
  const execution = facts.executions[0];
  const input = facts.inputs[0];
  const pendingNotifications = facts.notifications.filter((item) => item.Type === "task.needsUserInput");
  return sameGuid(task.Id, identity.taskId) && sameGuid(execution.Id, identity.executionId)
    && execution.CodexThreadId === identity.threadId && execution.CodexTurnId === identity.turnId
    && sameGuid(input.Id, identity.inputId) && sameGuid(input.TaskId, identity.taskId)
    && sameGuid(input.ExecutionId, identity.executionId) && typeof identity.requestId === "string"
    && input.RequestId === identity.requestId
    && input.ThreadId === identity.threadId && input.TurnId === identity.turnId
    && task.Status === 8 && execution.Status === 5 && input.Status === 2
    && facts.events.some((event) => event.EventType === "task.failed")
    && pendingNotifications.length === 1 && pendingNotifications[0].Status === 3
    && facts.notifications.filter((item) => item.Type === "task.failed").length === 1;
}

export function hasCleanInitialDatabaseFacts(facts) {
  return plainObject(facts) && Array.isArray(facts.tasks) && facts.tasks.length === 0
    && Number.isSafeInteger(facts.conversationCount) && facts.conversationCount >= 0
    && facts.conversationCount <= 1
    && plainObject(facts.messageProgress)
    && Number.isSafeInteger(facts.messageProgress.count) && facts.messageProgress.count === 0
    && Number.isSafeInteger(facts.messageProgress.maxSequence) && facts.messageProgress.maxSequence === 0;
}

export function hasPersistedAssistantReply(facts, conversationId, sessionId, afterSequence) {
  return plainObject(facts) && UUID_PATTERN.test(conversationId ?? "") && UUID_PATTERN.test(sessionId ?? "")
    && Number.isSafeInteger(afterSequence) && Array.isArray(facts.normalizedMessages)
    && facts.normalizedMessages.some((message) => plainObject(message)
      && message.Role === 1 && message.Status === 2
      && sameGuid(message.RealtimeSessionId, sessionId)
      && Number.isSafeInteger(message.Sequence) && message.Sequence > afterSequence);
}

function sameIdentity(left, right) {
  return ["taskId", "executionId", "threadId", "turnId", "inputId", "requestId", "requestIdIsString"]
    .every((key) => left?.[key] === right?.[key]);
}

function onlyFields(value, fields) {
  return plainObject(value) && Object.keys(value).every((key) => fields.includes(key));
}

function hasNativeApprovalIdentity(params) {
  return ["itemId", "threadId", "turnId"].every((key) => boundedProtocolId(params[key]))
    && Number.isSafeInteger(params.startedAtMs) && params.startedAtMs >= 0;
}

function requestsOnlyFixtureWrite(json, allowedRoot, target, execution) {
  let request;
  try { request = JSON.parse(json); } catch { return false; }
  if (!onlyFields(request, ["cwd", "itemId", "threadId", "turnId", "startedAtMs", "permissions", "reason", "environmentId"])
      || !hasNativeApprovalIdentity(request) || request.threadId !== execution.CodexThreadId || request.turnId !== execution.CodexTurnId
      || request.cwd !== allowedRoot || dirname(target) !== allowedRoot || resolve(target) !== target
      || (request.environmentId != null && request.environmentId !== "local")
      || (request.reason != null && typeof request.reason !== "string")
      || !onlyFields(request.permissions, ["fileSystem", "network"])) return false;
  const { fileSystem, network } = request.permissions;
  if (network != null && (!onlyFields(network, ["enabled"]) || (network.enabled != null && network.enabled !== false))) return false;
  if (!onlyFields(fileSystem, ["entries", "read", "write", "globScanMaxDepth"]) || fileSystem.globScanMaxDepth != null
      || (fileSystem.read != null && (!Array.isArray(fileSystem.read) || fileSystem.read.length !== 0))) return false;
  // The pinned protocol can describe the same write in entries and in its legacy write list.
  const writes = fileSystem.write ?? [];
  const entries = fileSystem.entries ?? [];
  return Array.isArray(writes) && writes.length <= 1 && writes.every((path) => path === target)
    && Array.isArray(entries) && entries.length <= 1 && entries.every((entry) =>
      onlyFields(entry, ["access", "path"]) && entry.access === "write"
      && onlyFields(entry.path, ["type", "path"]) && entry.path.type === "path" && entry.path.path === target)
    && (writes.length === 1 || entries.length === 1);
}

export function isPinnedFileChangeApproval(json) {
  let params;
  try { params = JSON.parse(json); } catch { return false; }
  return onlyFields(params, ["itemId", "startedAtMs", "threadId", "turnId", "grantRoot", "reason"])
    && hasNativeApprovalIdentity(params)
    && ["grantRoot", "reason"].every((key) => params[key] == null || typeof params[key] === "string");
}

export function canDenyFileChange(json, allowedRoot) {
  if (!isPinnedFileChangeApproval(json) || typeof allowedRoot !== "string"
      || !isAbsolute(allowedRoot) || resolve(allowedRoot) !== allowedRoot) return false;
  const { grantRoot } = JSON.parse(json);
  return grantRoot == null || grantRoot === allowedRoot;
}

export function hasOwnedRootWritePolicy(json, allowedRoot) {
  let value;
  try { value = JSON.parse(json); } catch { return false; }
  if (!plainObject(value) || typeof allowedRoot !== "string" || !isAbsolute(allowedRoot)
      || resolve(allowedRoot) !== allowedRoot) return false;
  const field = (lower, upper) => Object.hasOwn(value, lower) ? value[lower] : value[upper];
  const keys = Object.keys(value).map((key) => key[0].toLowerCase() + key.slice(1)).sort().join(",");
  return keys === "allowedRoots,network,readFiles,runCommands,writeFiles"
    && field("readFiles", "ReadFiles") === true && field("writeFiles", "WriteFiles") === true
    && field("runCommands", "RunCommands") === false && field("network", "Network") === false
    && Array.isArray(field("allowedRoots", "AllowedRoots"))
    && field("allowedRoots", "AllowedRoots").length === 1
    && field("allowedRoots", "AllowedRoots")[0] === allowedRoot;
}

export function manifestContains(json, targetPath, sha256, size) {
  let manifest;
  try { manifest = JSON.parse(json); } catch { return false; }
  if (!Array.isArray(manifest) || manifest.length !== 1 || !isAbsolute(targetPath)
      || !SHA256_PATTERN.test(sha256 ?? "") || !Number.isSafeInteger(size) || size < 0) return false;
  const [entry] = manifest;
  if (!plainObject(entry)) return false;
  const path = entry.Path ?? entry.path;
  const entrySize = entry.Size ?? entry.size;
  const entryHash = entry.Sha256 ?? entry.sha256;
  return typeof path === "string" && isAbsolute(path) && path === targetPath
    && entrySize === size && typeof entryHash === "string" && entryHash.toLowerCase() === sha256.toLowerCase();
}

export async function snapshotOwnedRoot(allowedRoot, signal) {
  checkAbort(signal);
  if (typeof allowedRoot !== "string" || !isAbsolute(allowedRoot) || resolve(allowedRoot) !== allowedRoot) {
    throw safeError("VALIDATION_FAILED");
  }
  const rootInfo = await lstat(allowedRoot);
  const root = await realpath(allowedRoot);
  checkAbort(signal);
  if (!rootInfo.isDirectory() || rootInfo.isSymbolicLink() || root !== allowedRoot) throw safeError("VALIDATION_FAILED");
  const entries = [];
  let totalBytes = 0;
  const walk = async (directory, prefix) => {
    const names = await readdir(directory);
    checkAbort(signal);
    if (entries.length + names.length > 256) throw safeError("VALIDATION_FAILED");
    names.sort((left, right) => left.localeCompare(right));
    for (const name of names) {
      checkAbort(signal);
      const relativePath = prefix === "" ? name : `${prefix}/${name}`;
      assertArtifactEntryAllowed(relativePath);
      const path = join(directory, name);
      const metadata = await lstat(path);
      checkAbort(signal);
      if (metadata.isSymbolicLink()) throw safeError("VALIDATION_FAILED");
      if (metadata.isDirectory()) {
        entries.push({ path: relativePath, type: "directory", size: 0, sha256: null });
        await walk(path, relativePath);
        continue;
      }
      if (!metadata.isFile() || metadata.size > 8 * 1024 * 1024) throw safeError("VALIDATION_FAILED");
      totalBytes += metadata.size;
      if (entries.length >= 256 || totalBytes > 32 * 1024 * 1024) throw safeError("VALIDATION_FAILED");
      const bytes = await readFile(path);
      checkAbort(signal);
      if (bytes.length !== metadata.size) throw safeError("VALIDATION_FAILED");
      entries.push({ path: relativePath, type: "file", size: bytes.length,
        sha256: createHash("sha256").update(bytes).digest("hex") });
    }
  };
  await walk(root, "");
  entries.sort(compareSnapshotRows);
  return { entries };
}

export function sameOwnedTree(before, after) {
  return plainObject(before) && plainObject(after) && Array.isArray(before.entries)
    && Array.isArray(after.entries) && JSON.stringify(before) === JSON.stringify(after);
}

export function rootAddsOnlyExpectedFile(before, after, expectedRelativePath, expectedSha256, expectedSize) {
  if (!plainObject(before) || !plainObject(after) || !Array.isArray(before.entries)
      || !Array.isArray(after.entries) || typeof expectedRelativePath !== "string"
      || expectedRelativePath.length === 0 || isAbsolute(expectedRelativePath)
      || expectedRelativePath.split(/[\\/]/).includes("..")
      || !SHA256_PATTERN.test(expectedSha256 ?? "") || !Number.isSafeInteger(expectedSize) || expectedSize < 0) return false;
  const oldByPath = new Map(before.entries.map((entry) => [entry.path, entry]));
  const newByPath = new Map(after.entries.map((entry) => [entry.path, entry]));
  if (oldByPath.size !== before.entries.length || newByPath.size !== after.entries.length) return false;
  for (const [path, oldEntry] of oldByPath) {
    if (JSON.stringify(newByPath.get(path)) !== JSON.stringify(oldEntry)) return false;
  }
  const additions = after.entries.filter((entry) => !oldByPath.has(entry.path));
  return additions.length === 1 && additions[0].path === expectedRelativePath
    && additions[0].type === "file" && additions[0].size === expectedSize
    && additions[0].sha256 === expectedSha256;
}

export async function createRestorationSnapshot(factsByTask, { allowedRoot, signal } = {}) {
  checkAbort(signal);
  if (!Array.isArray(factsByTask) || factsByTask.length < 1 || factsByTask.length > 16
      || typeof allowedRoot !== "string" || !isAbsolute(allowedRoot)) throw safeError("VALIDATION_FAILED");
  const rootInfo = await lstat(allowedRoot);
  const canonicalRoot = await realpath(allowedRoot);
  checkAbort(signal);
  if (!rootInfo.isDirectory() || rootInfo.isSymbolicLink() || canonicalRoot !== resolve(allowedRoot)) {
    throw safeError("VALIDATION_FAILED");
  }
  const taskSnapshots = [];
  const artifacts = [];
  let totalBytes = 0;
  const seenTasks = new Set();
  for (const facts of factsByTask) {
    checkAbort(signal);
    if (!plainObject(facts) || !Array.isArray(facts.tasks) || facts.tasks.length !== 1
        || !Array.isArray(facts.executions) || facts.executions.length !== 1
        || !Array.isArray(facts.inputs) || facts.inputs.length > 1
        || !Array.isArray(facts.approvals) || facts.approvals.length > 1
        || !Array.isArray(facts.notifications) || facts.notifications.length > 8
        || !Array.isArray(facts.events) || facts.events.length > 64) throw safeError("VALIDATION_FAILED");
    const task = facts.tasks[0];
    const execution = facts.executions[0];
    if (!sameGuid(task.Id, execution.TaskId) || seenTasks.has(String(task.Id).toLowerCase())) {
      throw safeError("VALIDATION_FAILED");
    }
    seenTasks.add(String(task.Id).toLowerCase());
    const taskProjection = {
      id: snapshotId(task.Id),
      conversationId: snapshotId(task.ConversationId),
      createdByMessageId: snapshotId(task.CreatedByMessageId),
      workerKind: snapshotStatus(task.WorkerKind),
      status: snapshotStatus(task.Status),
      execution: {
        id: snapshotId(execution.Id),
        taskId: snapshotId(execution.TaskId),
        workerKind: snapshotStatus(execution.WorkerKind),
        status: snapshotStatus(execution.Status),
        threadId: boundedProtocolId(execution.CodexThreadId) ? execution.CodexThreadId : null,
        turnId: boundedProtocolId(execution.CodexTurnId) ? execution.CodexTurnId : null
      },
      inputs: facts.inputs.map((input) => ({
        id: snapshotId(input.Id), taskId: snapshotId(input.TaskId), executionId: snapshotId(input.ExecutionId),
        requestId: boundedProtocolId(input.RequestId) ? input.RequestId : null,
        threadId: boundedProtocolId(input.ThreadId) ? input.ThreadId : null,
        turnId: boundedProtocolId(input.TurnId) ? input.TurnId : null,
        status: snapshotStatus(input.Status)
      })),
      approvals: facts.approvals.map((approval) => ({
        id: snapshotId(approval.Id), taskId: snapshotId(approval.TaskId), executionId: snapshotId(approval.ExecutionId),
        kind: snapshotStatus(approval.Kind), status: snapshotStatus(approval.Status), scope: approval.Scope
      })),
      notifications: facts.notifications.map((notification) => ({
        id: snapshotId(notification.Id), type: boundedProtocolId(notification.Type) ? notification.Type : null,
        status: snapshotStatus(notification.Status), approvalId: notification.ApprovalId == null ? null : snapshotId(notification.ApprovalId)
      })).sort(compareSnapshotRows),
      events: facts.events.map((event) => ({
        type: boundedProtocolId(event.EventType) ? event.EventType : null,
        clientEventId: boundedProtocolId(event.ClientEventId) ? event.ClientEventId : null
      })).sort(compareSnapshotRows)
    };
    if (taskProjection.inputs.some((input) => input.id === null || input.taskId === null || input.executionId === null)
        || taskProjection.approvals.some((approval) => approval.id === null || approval.taskId === null
          || approval.executionId === null || approval.kind === null || approval.status === null
          || ([1, 2].includes(approval.status) ? ![0, 1].includes(approval.scope) : approval.scope !== null))
        || taskProjection.notifications.some((notification) => notification.id === null || notification.type === null
          || notification.status === null)
        || taskProjection.events.some((event) => event.type === null)) throw safeError("VALIDATION_FAILED");
    taskSnapshots.push(taskProjection);
    let manifest;
    try { manifest = JSON.parse(execution.ArtifactManifestJson); } catch { throw safeError("VALIDATION_FAILED"); }
    if (!Array.isArray(manifest) || manifest.length > 128) throw safeError("VALIDATION_FAILED");
    for (const entry of manifest) {
      checkAbort(signal);
      if (!plainObject(entry)) throw safeError("VALIDATION_FAILED");
      const path = entry.Path ?? entry.path;
      const size = entry.Size ?? entry.size;
      const declaredHash = entry.Sha256 ?? entry.sha256;
      const sha256 = typeof declaredHash === "string" ? declaredHash.toLowerCase() : null;
      if (typeof path !== "string" || !isAbsolute(path) || resolve(path) !== path
          || !Number.isSafeInteger(size) || size < 0 || size > 8 * 1024 * 1024
          || !SHA256_PATTERN.test(sha256 ?? "")) throw safeError("VALIDATION_FAILED");
      const metadata = await lstat(path);
      checkAbort(signal);
      const canonicalPath = await realpath(path);
      checkAbort(signal);
      if (!metadata.isFile() || metadata.isSymbolicLink() || canonicalPath !== path
          || !isWithin(canonicalPath, canonicalRoot) || metadata.size !== size) throw safeError("VALIDATION_FAILED");
      totalBytes += size;
      if (totalBytes > 32 * 1024 * 1024) throw safeError("VALIDATION_FAILED");
      const bytes = await readFile(path);
      checkAbort(signal);
      const actualHash = createHash("sha256").update(bytes).digest("hex");
      if (bytes.length !== size || actualHash !== sha256) throw safeError("VALIDATION_FAILED");
      artifacts.push({
        taskId: taskProjection.id,
        path: relative(canonicalRoot, canonicalPath).split(sep).join("/"),
        size,
        sha256: actualHash
      });
    }
  }
  taskSnapshots.sort(compareSnapshotRows);
  artifacts.sort(compareSnapshotRows);
  return { tasks: taskSnapshots, artifacts };
}

export function allNotificationsSettled(facts) {
  return !Array.isArray(facts?.notifications)
    || facts.notifications.every((notification) => notification?.Status !== 0);
}

export function sameRestorationSnapshot(before, after) {
  return plainObject(before) && plainObject(after)
    && Array.isArray(before.tasks) && Array.isArray(after.tasks)
    && Array.isArray(before.artifacts) && Array.isArray(after.artifacts)
    && JSON.stringify(before) === JSON.stringify(after);
}

export function priorApprovalReplayIsIsolated({ replayStatus, beforeSnapshot, afterSnapshot,
  beforeTree, afterTree, source, target } = {}) {
  return replayStatus === 200 && plainObject(source) && plainObject(target)
    && UUID_PATTERN.test(source.taskId ?? "") && UUID_PATTERN.test(source.executionId ?? "")
    && UUID_PATTERN.test(source.approvalId ?? "") && UUID_PATTERN.test(target.taskId ?? "")
    && UUID_PATTERN.test(target.executionId ?? "") && UUID_PATTERN.test(target.approvalId ?? "")
    && !sameGuid(source.taskId, target.taskId) && !sameGuid(source.executionId, target.executionId)
    && !sameGuid(source.approvalId, target.approvalId)
    && sameRestorationSnapshot(beforeSnapshot, afterSnapshot)
    && sameOwnedTree(beforeTree, afterTree)
    && snapshotContainsApproval(beforeSnapshot, source, 1, 0)
    && snapshotContainsApproval(beforeSnapshot, target, 0, null)
    && snapshotContainsApproval(afterSnapshot, source, 1, 0)
    && snapshotContainsApproval(afterSnapshot, target, 0, null);
}

function snapshotContainsApproval(snapshot, approval, status, scope) {
  const task = snapshot.tasks.find((item) => item.id === String(approval.taskId).toLowerCase());
  return task?.approvals.some((item) => item.id === String(approval.approvalId).toLowerCase()
    && item.taskId === String(approval.taskId).toLowerCase()
    && item.executionId === String(approval.executionId).toLowerCase()
    && item.status === status && item.scope === scope) === true;
}

function snapshotContainsArtifact(snapshot, approved) {
  return snapshot.artifacts.some((item) => item.taskId === String(approved.taskId).toLowerCase()
    && item.path === approved.artifactPathRelative && item.path.length > 0
    && item.sha256 === approved.artifactHash && item.size === approved.artifactSize);
}

function snapshotId(value) {
  return UUID_PATTERN.test(value ?? "") ? value.toLowerCase() : null;
}

function snapshotStatus(value) {
  return Number.isSafeInteger(value) && value >= 0 && value <= 32 ? value : null;
}

function boundedProtocolId(value) {
  return typeof value === "string" && value.length >= 1 && value.length <= 128
    && /^[A-Za-z0-9][A-Za-z0-9._:-]*$/.test(value);
}

function compareSnapshotRows(left, right) {
  return JSON.stringify(left).localeCompare(JSON.stringify(right));
}

async function replayApprovalDecision(session, approvalId, decision, fetcher, signal, idempotencyApprovalId = approvalId) {
  if (typeof fetcher !== "function" || !UUID_PATTERN.test(approvalId ?? "")
      || !UUID_PATTERN.test(idempotencyApprovalId ?? "")
      || !["approve", "deny"].includes(decision)
      || typeof session?.isolation?.localBearer !== "string") throw safeError("VALIDATION_FAILED");
  const scope = "once";
  const clientRequestId = `approval-decision:${idempotencyApprovalId.toLowerCase()}:${decision}:${scope}`;
  const timeoutSignal = AbortSignal.timeout(10_000);
  const requestSignal = signal ? AbortSignal.any([signal, timeoutSignal]) : timeoutSignal;
  const response = await fetcher(`http://127.0.0.1:${session.isolation.port}/api/v1/approvals/${approvalId}/decision`, {
    method: "POST",
    redirect: "error",
    headers: {
      Authorization: `Bearer ${session.isolation.localBearer}`,
      "Content-Type": "application/json",
      "Idempotency-Key": clientRequestId
    },
    body: JSON.stringify({ decision, scope, clientRequestId }),
    signal: requestSignal
  });
  checkAbort(signal);
  if (!response?.ok) throw safeError("VALIDATION_FAILED");
  let value;
  try { value = await response.json(); } catch { throw safeError("VALIDATION_FAILED"); }
  checkAbort(signal);
  const expectedStatus = decision === "approve" ? "approved" : "denied";
  if (!plainObject(value) || !sameGuid(value.id, approvalId) || value.status !== expectedStatus || value.scope !== "once") {
    throw safeError("VALIDATION_FAILED");
  }
  return { status: response.status };
}

export function sameRestoredIds(expected, observed) {
  if (!Array.isArray(expected) || !Array.isArray(observed) || expected.length !== observed.length) return false;
  const remaining = new Set(expected.map(snapshotId));
  return !remaining.has(null) && remaining.size === expected.length
    && observed.every((id) => remaining.delete(snapshotId(id)));
}

function sortedIds(values) {
  return values.map((value) => String(value).toLowerCase()).sort();
}

function isDesktopAutomationPage(value) {
  return value !== null && typeof value === "object"
    && ["readTestId", "clickTestId", "fillFixtureInput", "hasPendingInput", "answerPendingInput", "hasCancelledTask",
      "pauseSignalR", "resumeSignalR", "getSignalRState", "close"]
      .every((name) => typeof value[name] === "function");
}

async function pollBounded(read, ready, timeoutMs, sleep, signal) {
  const deadline = performance.now() + timeoutMs;
  while (performance.now() < deadline) {
    checkAbort(signal);
    const value = await read();
    checkAbort(signal);
    if (ready(value)) return value;
    await sleep(Math.min(500, Math.max(1, deadline - performance.now())), signal);
    checkAbort(signal);
  }
  throw safeError("TIMEOUT");
}

async function waitForExit(owned, sleep = delay, signal) {
  await pollBounded(async () => owned.isRunning() ? null : true, Boolean, 30_000, sleep, signal);
}

async function delay(milliseconds, signal) {
  if (signal?.aborted) throw safeError("INTERRUPTED");
  await new Promise((resolvePromise, rejectPromise) => {
    let timer;
    const cleanup = () => signal?.removeEventListener("abort", onAbort);
    const finish = (error) => {
      clearTimeout(timer);
      cleanup();
      if (error) rejectPromise(error);
      else resolvePromise();
    };
    const onAbort = () => finish(safeError("INTERRUPTED"));
    timer = setTimeout(() => finish(), milliseconds);
    signal?.addEventListener("abort", onAbort, { once: true });
    if (signal?.aborted) onAbort();
  });
}

function abortFailureCode(signal) {
  return signal?.reason === "TIMEOUT" ? "TIMEOUT" : "INTERRUPTED";
}

function checkAbort(signal) {
  if (signal?.aborted) throw safeError(abortFailureCode(signal));
}

function sameGuid(left, right) {
  return typeof left === "string" && typeof right === "string" && left.toLowerCase() === right.toLowerCase();
}

function plainObject(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value)
    && Object.getPrototypeOf(value) === Object.prototype;
}

export function createFinalScenarioEvidence(id, observation, startedAt = new Date()) {
  return projectScenarioResult(id, observation, startedAt);
}

async function enumeratePackageTree(kind, root) {
  const entries = [];
  const walk = async (directory, prefix = "") => {
    const names = await readdir(directory);
    names.sort((left, right) => left.localeCompare(right));
    for (const name of names) {
      const path = prefix === "" ? name : `${prefix}/${name}`;
      assertArtifactEntryAllowed(path);
      const absolutePath = join(directory, name);
      const metadata = await lstat(absolutePath);
      if (metadata.isSymbolicLink()) {
        const target = await realpath(absolutePath);
        if (!isWithin(target, root)) throw safeError("VALIDATION_FAILED");
        entries.push({
          component: kind,
          path: `${kind}/${path}`,
          absolutePath,
          bytes: Buffer.byteLength(await readlink(absolutePath)),
          type: "symlink",
          linkText: await readlink(absolutePath),
          targetPath: relative(root, target)
        });
      } else if (metadata.isDirectory()) {
        entries.push({ component: kind, path: `${kind}/${path}/`, absolutePath, bytes: 0, type: "directory" });
        await walk(absolutePath, path);
      } else if (metadata.isFile()) {
        entries.push({ component: kind, path: `${kind}/${path}`, absolutePath, bytes: metadata.size, type: "file" });
      } else {
        throw safeError("VALIDATION_FAILED");
      }
    }
  };
  await walk(root);
  return entries;
}

function projectScenarioResult(id, observation, startedAt) {
  if (!SCENARIO_IDS.includes(id) || observation?.observed !== true
      || !["PASS", "FAIL", "BLOCKED"].includes(observation.status)) {
    throw safeError("SCENARIO_DRIVER_FAILED");
  }
  const failureCode = FAILURE_CODES.has(observation.errorCategory) ? observation.errorCategory : undefined;
  if (observation.status !== "PASS" && failureCode === undefined) throw safeError("SCENARIO_DRIVER_FAILED");
  const finishedAt = new Date();
  const scenario = {
    id,
    status: observation.status,
    startedAtUtc: startedAt.toISOString(),
    finishedAtUtc: finishedAt.toISOString(),
    durationMs: Math.min(10 * 60 * 1000, Math.max(0, finishedAt.getTime() - startedAt.getTime()))
  };
  if (observation.status !== "PASS") {
    scenario.errorCategory = ERROR_CATEGORIES.has(failureCode) ? failureCode : "SCENARIO_DRIVER_FAILED";
  }
  if (observation.counts !== undefined) scenario.counts = observation.counts;
  if (observation.ids !== undefined) scenario.ids = observation.ids;
  if (observation.artifactPaths !== undefined) scenario.artifactPaths = observation.artifactPaths;
  return { ...scenario, observed: true, failureCode };
}

function unobservedScenario(id, failureCode) {
  const now = new Date().toISOString();
  const code = FAILURE_CODES.has(failureCode) ? failureCode : "UNVERIFIED";
  return {
    id,
    status: "UNVERIFIED",
    startedAtUtc: now,
    finishedAtUtc: now,
    durationMs: 0,
    errorCategory: ERROR_CATEGORIES.has(code) ? code : "UNVERIFIED",
    observed: false,
    failureCode: code
  };
}

export function buildEvidence({ runId, baselineSha, candidateSha, startedAtUtc, finishedAtUtc, status,
  executionStatus, scenarios, budgets, preflight, controllerFailureCode, controllerFailureCodes = [] }) {
  const checks = preflight?.checks ?? {};
  const platform = checks.platform ?? {};
  const toolchain = checks.toolchain ?? {};
  const usedBudgets = budgets?.used;
  const limits = budgets?.limits;
  const safeScenarios = scenarios.map((scenario) => {
    const copy = { ...scenario };
    delete copy.observed;
    delete copy.failureCode;
    delete copy.counts;
    if (copy.errorCategory !== undefined) copy.errorCategory = evidenceErrorCategory(copy.errorCategory);
    return copy;
  });
  return createEvidence({
    runId,
    baselineSha,
    candidateSha,
    startedAtUtc,
    finishedAtUtc,
    status,
    platform: {
      os: allowedPlatform(platform.platform),
      arch: allowedArch(platform.arch),
      osVersion: boundedVersion(platform.osVersion)
    },
    toolchain: {
      node: boundedVersion(toolchain.node),
      pnpm: boundedVersion(toolchain.pnpm),
      dotnet: boundedVersion(toolchain.dotnetSdk),
      codex: boundedVersion(toolchain.codex)
    },
    provider: DEFAULT_PROVIDER_METADATA,
    executionStatus,
    budgets: { limits: budgetValues(limits), used: budgetValues(usedBudgets) },
    scenarios: safeScenarios,
    errors: failureCategories(safeScenarios, [...controllerFailureCodes, controllerFailureCode]),
    secretScan: { passed: true },
    securityRemediation: { status: SECURITY_STATUS }
  });
}

function failureCategories(scenarios, controllerFailureCodes) {
  const categories = [...new Set(scenarios.flatMap((scenario) =>
    scenario.status === "PASS" ? [] : [evidenceErrorCategory(scenario.errorCategory)]))];
  for (const code of controllerFailureCodes) {
    if (code !== undefined) categories.push(evidenceErrorCategory(code));
  }
  return [...new Set(categories)].slice(0, 32).map((category) => ({ category }));
}

export function assertDelegationAvailable(budgets) {
  if (!hasCompleteBudgetLedger(budgets)) throw safeError("VALIDATION_FAILED");
  if (budgets.used.delegationAttempts >= budgets.limits.delegationAttempts) throw safeError("BUDGET_EXHAUSTED");
}

function validBudget(value) {
  if (!hasCompleteBudgetLedger(value)) return false;
  return Object.entries(value.used).every(([key, amount]) => amount <= value.limits[key]);
}

function hasCompleteBudgetLedger(value) {
  const expected = FINAL_ACCEPTANCE_BUDGETS;
  if (!plainObject(value) || !plainObject(value.limits) || !plainObject(value.used)) return false;
  const keys = Object.keys(expected).sort().join(",");
  return Object.keys(value.limits).sort().join(",") === keys
    && Object.keys(value.used).sort().join(",") === keys
    && Object.entries(expected).every(([key, limit]) => value.limits[key] === limit
      && Number.isSafeInteger(value.used[key]) && value.used[key] >= 0);
}

function exceededBudget(value) {
  return value?.used !== null && typeof value?.used === "object"
    && Object.entries(FINAL_ACCEPTANCE_BUDGETS).some(([key, limit]) => Number.isSafeInteger(value.used[key]) && value.used[key] > limit);
}

function budgetValues(value) {
  const keys = ["providerRequests", "realtimeConnections", "delegationAttempts", "codexTasks", "retries"];
  if (!plainObject(value) || Object.keys(value).sort().join(",") !== keys.slice().sort().join(",")
      || keys.some((key) => !Number.isSafeInteger(value[key]) || value[key] < 0)) {
    throw safeError("VALIDATION_FAILED");
  }
  return Object.fromEntries(keys.map((key) => [key, value[key]]));
}

function evidenceErrorCategory(code) {
  const normalized = EVIDENCE_ERROR_REMAP[code] ?? code;
  return EVIDENCE_ERROR_CATEGORIES.has(normalized) ? normalized : "SCENARIO_DRIVER_FAILED";
}

function firstScenarioFailure(scenarios) {
  return scenarios.find((scenario) => scenario.status !== "PASS")?.failureCode;
}

function safeFailureCode(error) {
  return FAILURE_CODES.has(error?.code) ? error.code : "SCENARIO_DRIVER_FAILED";
}

function mapSessionFailure(status) {
  if (["BLOCKED_SECURITY_REMEDIATION", "BLOCKED_PROVIDER_CONFIG", "BLOCKED_PROVIDER_ACCESS",
    "BLOCKED_CODEX_AUTH", "BLOCKED_TOOLCHAIN", "LIVE_BUDGET_EXHAUSTED"].includes(status)) {
    return status === "LIVE_BUDGET_EXHAUSTED" ? "BUDGET_EXHAUSTED" : status;
  }
  return "SCENARIO_DRIVER_FAILED";
}

function terminalResult(status, failureCode) {
  return {
    schemaVersion: 1,
    scenario: "phase9b-final-acceptance",
    status,
    executionStatus: "STOPPED",
    failureCode,
    scenarioStatuses: SCENARIO_IDS.map((id) => ({ id, status: "UNVERIFIED" })),
    cleanupPassed: false,
    bindingPassed: false,
    budgetValid: false,
    evidenceWritten: false
  };
}

async function readBaselineSha(repositoryRoot) {
  const { stdout } = await execFile("git", ["merge-base", "origin/main", "HEAD"], {
    cwd: repositoryRoot, maxBuffer: 16 * 1024
  });
  const sha = stdout.trim();
  if (!/^[a-f0-9]{40,64}$/.test(sha)) throw safeError("VALIDATION_FAILED");
  return sha;
}

function allowedPlatform(value) {
  return ["darwin", "linux", "win32", "unknown", "unsupported"].includes(value) ? value : "unknown";
}

function allowedArch(value) {
  return ["arm64", "x64", "unknown", "unsupported"].includes(value) ? value : "unknown";
}

function boundedVersion(value) {
  return typeof value === "string" && /^[A-Za-z0-9.+_-]{1,32}$/.test(value) ? value : "unknown";
}

function isWithin(path, root) {
  const relativePath = relative(root, path);
  return relativePath === "" || relativePath !== ".." && !relativePath.startsWith(`..${sep}`) && !isAbsolute(relativePath);
}

function safeError(code) {
  const error = new Error("Final acceptance stopped.");
  error.code = FAILURE_CODES.has(code) ? code : "SCENARIO_DRIVER_FAILED";
  return error;
}

async function main(argv = process.argv.slice(2)) {
  const controller = new AbortController();
  const abortForSignal = () => controller.abort("INTERRUPTED");
  const runtimeTimer = setTimeout(() => controller.abort("TIMEOUT"), FINAL_RUNTIME_TIMEOUT_MS);
  runtimeTimer.unref?.();
  process.once("SIGINT", abortForSignal);
  process.once("SIGTERM", abortForSignal);
  try {
    const result = await runFinalAcceptance({ argv, signal: controller.signal });
    process.stdout.write(`${JSON.stringify(result)}\n`);
    if (!["PASS", "LIVE_PARTIAL"].includes(result.status)) process.exitCode = 1;
  } finally {
    clearTimeout(runtimeTimer);
    process.removeListener("SIGINT", abortForSignal);
    process.removeListener("SIGTERM", abortForSignal);
  }
}

if (process.argv[1] !== undefined && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main().catch(() => {
    process.stdout.write(`${JSON.stringify(terminalResult("FAIL", "SCENARIO_DRIVER_FAILED"))}\n`);
    process.exitCode = 1;
  });
}
