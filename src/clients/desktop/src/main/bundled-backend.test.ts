import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import test from "node:test";
import {
  BundledBackendManager,
  isLoopbackBackendUrl,
  resolveBackendDataDirectory,
  resolveBundledApiExecutablePath,
  type BundledBackendProcess
} from "./bundled-backend.js";

class FakeChildProcess extends EventEmitter implements BundledBackendProcess {
  public killed = false;
  public exitCode: number | null = null;
  public readonly signals: Array<NodeJS.Signals | number | undefined> = [];

  public kill(signal?: NodeJS.Signals | number): boolean {
    this.signals.push(signal);
    this.killed = true;
    this.exitCode = 0;
    queueMicrotask(() => this.emit("exit", 0, signal ?? null));
    return true;
  }
}

test("isLoopbackBackendUrl allows only http loopback origins", () => {
  assert.equal(isLoopbackBackendUrl("http://127.0.0.1:5004"), true);
  assert.equal(isLoopbackBackendUrl("http://localhost:5004"), true);
  assert.equal(isLoopbackBackendUrl("http://[::1]:5004"), true);
  assert.equal(isLoopbackBackendUrl("https://127.0.0.1:5004"), false);
  assert.equal(isLoopbackBackendUrl("http://192.168.1.20:5004"), false);
  assert.equal(isLoopbackBackendUrl("not-a-url"), false);
});

test("resolveBundledApiExecutablePath respects smoke mode, opt-out, override, and packaged Resources", () => {
  assert.equal(
    resolveBundledApiExecutablePath({
      isPackaged: true,
      resourcesPath: "/Applications/Jarvis.app/Contents/Resources",
      env: { JARVIS_DESKTOP_SMOKE_MARKER: "/tmp/marker.json" },
      exists: () => true
    }),
    undefined
  );

  assert.equal(
    resolveBundledApiExecutablePath({
      isPackaged: true,
      resourcesPath: "/Applications/Jarvis.app/Contents/Resources",
      env: { JARVIS_DISABLE_BUNDLED_API: "1" },
      exists: () => true
    }),
    undefined
  );

  assert.equal(
    resolveBundledApiExecutablePath({
      isPackaged: false,
      env: { JARVIS_BUNDLED_API_PATH: "/custom/Jarvis.Api" },
      exists: path => path === "/custom/Jarvis.Api"
    }),
    "/custom/Jarvis.Api"
  );

  assert.equal(
    resolveBundledApiExecutablePath({
      isPackaged: true,
      resourcesPath: "/Applications/Jarvis.app/Contents/Resources",
      platform: "darwin",
      env: {},
      exists: path => path === "/Applications/Jarvis.app/Contents/Resources/api/Jarvis.Api"
    }),
    "/Applications/Jarvis.app/Contents/Resources/api/Jarvis.Api"
  );
});

test("resolveBackendDataDirectory uses Application Support on macOS and respects JARVIS_DATA_DIR", () => {
  assert.equal(
    resolveBackendDataDirectory({
      platform: "darwin",
      homeDir: "/Users/hobo",
      userDataDir: "/Users/hobo/Library/Application Support/@jarvis/desktop",
      env: {}
    }),
    "/Users/hobo/Library/Application Support/Jarvis"
  );

  assert.equal(
    resolveBackendDataDirectory({
      platform: "darwin",
      homeDir: "/Users/hobo",
      userDataDir: "/Users/hobo/Library/Application Support/@jarvis/desktop",
      env: { JARVIS_DATA_DIR: "/tmp/jarvis-custom-data" }
    }),
    "/tmp/jarvis-custom-data"
  );
});

test("BundledBackendManager reuses an already-running healthy backend without spawning", async () => {
  let spawnCalls = 0;
  const manager = new BundledBackendManager({
    probeHealth: async () => true,
    spawnProcess: () => {
      spawnCalls += 1;
      return new FakeChildProcess();
    }
  });

  const result = await manager.ensureStarted({
    backendBaseUrl: "http://127.0.0.1:5004",
    executablePath: "/Applications/Jarvis.app/Contents/Resources/api/Jarvis.Api",
    dataDir: "/Users/hobo/Library/Application Support/Jarvis"
  });

  assert.equal(result.status, "reused");
  assert.equal(spawnCalls, 0);
  await manager.stop();
});

test("BundledBackendManager spawns bundled API with expected env and stops it cleanly", async () => {
  let probeCount = 0;
  let capturedCommand = "";
  let capturedArgs: string[] = [];
  let capturedEnv: NodeJS.ProcessEnv | undefined;
  let closedFd = -1;
  const fakeChild = new FakeChildProcess();

  const manager = new BundledBackendManager({
    probeHealth: async () => {
      probeCount += 1;
      return probeCount >= 3;
    },
    ensureDir: () => undefined,
    openLogFile: () => 42,
    closeLogFile: fd => {
      closedFd = fd;
    },
    delay: async () => undefined,
    spawnProcess: (command, args, options) => {
      capturedCommand = command;
      capturedArgs = args;
      capturedEnv = options.env;
      return fakeChild;
    },
    env: {}
  });

  const result = await manager.ensureStarted({
    backendBaseUrl: "http://127.0.0.1:5004",
    bearerToken: "test-bearer-token-at-least-32-characters-long",
    executablePath: "/Applications/Jarvis.app/Contents/Resources/api/Jarvis.Api",
    dataDir: "/Users/hobo/Library/Application Support/Jarvis",
    startupTimeoutMs: 5_000,
    pollIntervalMs: 1
  });

  assert.equal(result.status, "started");
  assert.equal(closedFd, 42);
  assert.equal(capturedCommand, "/Applications/Jarvis.app/Contents/Resources/api/Jarvis.Api");
  assert.deepEqual(capturedArgs, ["--urls", "http://127.0.0.1:5004"]);
  assert.equal(capturedEnv?.JARVIS_DATA_DIR, "/Users/hobo/Library/Application Support/Jarvis");
  assert.equal(
    capturedEnv?.JARVIS_LOCAL_CONFIG_PATH,
    "/Users/hobo/Library/Application Support/Jarvis/appsettings.local.json"
  );
  assert.equal(
    capturedEnv?.ConnectionStrings__Jarvis,
    "Data Source=/Users/hobo/Library/Application Support/Jarvis/jarvis.db"
  );
  assert.equal(
    capturedEnv?.Authentication__BearerToken,
    "test-bearer-token-at-least-32-characters-long"
  );

  await manager.stop();
  assert.deepEqual(fakeChild.signals, ["SIGTERM"]);
});

test("BundledBackendManager returns failed when spawned child exits before becoming healthy", async () => {
  const fakeChild = new FakeChildProcess();
  const manager = new BundledBackendManager({
    probeHealth: async () => false,
    ensureDir: () => undefined,
    openLogFile: () => 11,
    closeLogFile: () => undefined,
    delay: async () => {
      fakeChild.exitCode = 1;
      fakeChild.emit("exit", 1, null);
    },
    spawnProcess: () => fakeChild,
    env: {}
  });

  const result = await manager.ensureStarted({
    backendBaseUrl: "http://127.0.0.1:5004",
    executablePath: "/Applications/Jarvis.app/Contents/Resources/api/Jarvis.Api",
    dataDir: "/Users/hobo/Library/Application Support/Jarvis",
    startupTimeoutMs: 1_000,
    pollIntervalMs: 1
  });

  assert.equal(result.status, "failed");
  assert.match(result.detail ?? "", /jarvis-api\.log/);
});

test("BundledBackendManager skips non-loopback URLs", async () => {
  const manager = new BundledBackendManager();
  const result = await manager.ensureStarted({
    backendBaseUrl: "https://remote.example.com",
    executablePath: "/Applications/Jarvis.app/Contents/Resources/api/Jarvis.Api",
    dataDir: "/tmp/jarvis"
  });
  assert.equal(result.status, "skipped");
});
