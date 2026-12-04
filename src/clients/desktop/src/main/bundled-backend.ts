import { spawn, type SpawnOptions } from "node:child_process";
import { closeSync, existsSync, mkdirSync, openSync } from "node:fs";
import { homedir } from "node:os";
import { isAbsolute, join } from "node:path";

const loopbackHosts = new Set(["127.0.0.1", "localhost", "::1", "[::1]"]);

export type BundledBackendStartStatus = "reused" | "started" | "skipped" | "failed";

export type BundledBackendStartResult = {
  status: BundledBackendStartStatus;
  detail?: string;
};

export type BundledBackendStartOptions = {
  backendBaseUrl: string;
  bearerToken?: string;
  executablePath?: string;
  dataDir: string;
  startupTimeoutMs?: number;
  pollIntervalMs?: number;
};

export type BundledBackendProcess = {
  readonly killed: boolean;
  readonly exitCode: number | null;
  kill: (signal?: NodeJS.Signals | number) => boolean;
  once: {
    (event: "exit", listener: (code: number | null, signal: NodeJS.Signals | null) => void): unknown;
    (event: "error", listener: (error: Error) => void): unknown;
  };
};

export type BundledBackendDependencies = {
  probeHealth: (healthUrl: string, timeoutMs: number) => Promise<boolean>;
  spawnProcess: (command: string, args: string[], options: SpawnOptions) => BundledBackendProcess;
  ensureDir: (path: string) => void;
  openLogFile: (path: string) => number;
  closeLogFile: (fd: number) => void;
  delay: (ms: number) => Promise<void>;
  now: () => number;
  env: NodeJS.ProcessEnv;
};

const defaultDependencies: BundledBackendDependencies = {
  probeHealth: async (healthUrl: string, timeoutMs: number): Promise<boolean> => {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeoutMs);
    try {
      const response = await fetch(healthUrl, {
        method: "GET",
        signal: controller.signal
      });
      return response.ok;
    } catch {
      return false;
    } finally {
      clearTimeout(timer);
    }
  },
  spawnProcess: (command: string, args: string[], options: SpawnOptions): BundledBackendProcess =>
    spawn(command, args, options),
  ensureDir: (path: string): void => {
    mkdirSync(path, { recursive: true, mode: 0o700 });
  },
  openLogFile: (path: string): number => openSync(path, "a", 0o600),
  closeLogFile: (fd: number): void => {
    closeSync(fd);
  },
  delay: (ms: number): Promise<void> => new Promise(resolve => setTimeout(resolve, ms)),
  now: (): number => Date.now(),
  env: process.env
};

export function isLoopbackBackendUrl(baseUrl: string): boolean {
  try {
    const parsed = new URL(baseUrl);
    return parsed.protocol === "http:" && loopbackHosts.has(parsed.hostname.toLowerCase());
  } catch {
    return false;
  }
}

export function resolveBundledApiExecutablePath(options: {
  isPackaged: boolean;
  resourcesPath?: string;
  platform?: NodeJS.Platform;
  env?: NodeJS.ProcessEnv;
  exists?: (path: string) => boolean;
}): string | undefined {
  const env = options.env ?? process.env;
  if (env.JARVIS_DISABLE_BUNDLED_API === "1" || Boolean(env.JARVIS_DESKTOP_SMOKE_MARKER)) {
    return undefined;
  }

  const exists = options.exists ?? existsSync;
  const overridePath = env.JARVIS_BUNDLED_API_PATH?.trim();
  if (overridePath) {
    return exists(overridePath) ? overridePath : undefined;
  }

  if (!options.isPackaged || !options.resourcesPath) {
    return undefined;
  }

  const platform = options.platform ?? process.platform;
  const binaryName = platform === "win32" ? "Jarvis.Api.exe" : "Jarvis.Api";
  const candidate = join(options.resourcesPath, "api", binaryName);
  return exists(candidate) ? candidate : undefined;
}

export function resolveBackendDataDirectory(options: {
  platform?: NodeJS.Platform;
  homeDir?: string;
  userDataDir: string;
  env?: NodeJS.ProcessEnv;
}): string {
  const env = options.env ?? process.env;
  const override = env.JARVIS_DATA_DIR?.trim();
  if (override && isAbsolute(override)) {
    return override;
  }

  const platform = options.platform ?? process.platform;
  if (platform === "darwin") {
    return join(options.homeDir ?? homedir(), "Library", "Application Support", "Jarvis");
  }

  return join(options.userDataDir, "backend");
}

export class BundledBackendManager {
  private readonly deps: BundledBackendDependencies;
  private child: BundledBackendProcess | undefined;
  private stopPromise: Promise<void> | undefined;

  public constructor(dependencies: Partial<BundledBackendDependencies> = {}) {
    this.deps = { ...defaultDependencies, ...dependencies };
  }

  public async ensureStarted(options: BundledBackendStartOptions): Promise<BundledBackendStartResult> {
    if (!options.executablePath || !isLoopbackBackendUrl(options.backendBaseUrl)) {
      return { status: "skipped" };
    }

    const origin = new URL(options.backendBaseUrl).origin;
    const healthUrl = new URL("/api/v1/phase0/health", origin).toString();
    if (await this.deps.probeHealth(healthUrl, 1_500)) {
      return { status: "reused" };
    }

    const logsDir = join(options.dataDir, "logs");
    this.deps.ensureDir(options.dataDir);
    this.deps.ensureDir(logsDir);

    const logFd = this.deps.openLogFile(join(logsDir, "jarvis-api.log"));
    let spawned: BundledBackendProcess;
    try {
      const childEnv: NodeJS.ProcessEnv = {
        ...this.deps.env,
        ASPNETCORE_ENVIRONMENT: this.deps.env.ASPNETCORE_ENVIRONMENT || "Development",
        JARVIS_DATA_DIR: options.dataDir,
        JARVIS_LOCAL_CONFIG_PATH: join(options.dataDir, "appsettings.local.json"),
        ConnectionStrings__Jarvis: `Data Source=${join(options.dataDir, "jarvis.db")}`
      };
      if (options.bearerToken) {
        childEnv.Authentication__BearerToken = options.bearerToken;
      }

      spawned = this.deps.spawnProcess(options.executablePath, ["--urls", origin], {
        cwd: options.dataDir,
        env: childEnv,
        stdio: ["ignore", logFd, logFd]
      });
    } finally {
      this.deps.closeLogFile(logFd);
    }

    this.child = spawned;
    let exited = false;
    const markExited = (): void => {
      exited = true;
      if (this.child === spawned) {
        this.child = undefined;
      }
    };
    spawned.once("exit", markExited);
    spawned.once("error", markExited);

    const timeoutMs = options.startupTimeoutMs ?? 20_000;
    const pollIntervalMs = options.pollIntervalMs ?? 250;
    const deadline = this.deps.now() + timeoutMs;

    while (!exited && this.deps.now() < deadline) {
      if (await this.deps.probeHealth(healthUrl, 1_000)) {
        return { status: "started" };
      }
      if (exited) {
        break;
      }
      await this.deps.delay(pollIntervalMs);
    }

    await this.stop();
    return {
      status: "failed",
      detail: "内置 Jarvis.Api 启动失败，请检查日志 ~/Library/Application Support/Jarvis/logs/jarvis-api.log"
    };
  }

  public async stop(): Promise<void> {
    if (this.stopPromise) {
      return this.stopPromise;
    }

    const active = this.child;
    if (!active || active.exitCode !== null || active.killed) {
      this.child = undefined;
      return;
    }

    this.stopPromise = (async () => {
      try {
        await new Promise<void>(resolve => {
          let settled = false;
          const finish = (): void => {
            if (!settled) {
              settled = true;
              clearTimeout(forceKillTimer);
              resolve();
            }
          };

          const forceKillTimer = setTimeout(() => {
            try {
              if (active.exitCode === null) {
                active.kill("SIGKILL");
              }
            } catch {
              // Process may have exited concurrently.
            }
            finish();
          }, 3_000);

          active.once("exit", finish);
          active.once("error", finish);
          try {
            if (!active.kill("SIGTERM")) {
              finish();
            }
          } catch {
            finish();
          }
        });
      } finally {
        if (this.child === active) {
          this.child = undefined;
        }
        this.stopPromise = undefined;
      }
    })();

    return this.stopPromise;
  }
}
