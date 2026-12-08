import { randomUUID } from "node:crypto";
import type { Stats } from "node:fs";
import {
  chmod,
  lstat,
  mkdir,
  open,
  readFile,
  realpath,
  rename,
  rm
} from "node:fs/promises";
import { isAbsolute, join, relative, resolve } from "node:path";
import {
  DEFAULT_SHORTCUT_CONFIG,
  validateShortcutConfig,
  type DesktopShortcutConfig,
  type DesktopShortcutInput
} from "./desktop-shortcuts.js";

const storageDirectoryName = "desktop";
const storageFileName = "desktop-shortcuts.json";

type StorePaths = {
  root: string;
  directory: string;
  file: string;
};

export class DesktopShortcutStore {
  private readonly userDataDirectory: string;
  private readonly now: () => Date;

  public constructor(userDataDirectory: string, now: () => Date = () => new Date()) {
    if (!isAbsolute(userDataDirectory)) {
      throw new Error("User data directory must be an absolute path.");
    }
    this.userDataDirectory = resolve(userDataDirectory);
    this.now = now;
  }

  public async get(): Promise<DesktopShortcutConfig> {
    const paths = await this.resolveStorage(false);
    if (!paths) {
      return { ...DEFAULT_SHORTCUT_CONFIG };
    }
    const metadata = await lstatOrMissing(paths.file);
    if (!metadata) {
      return { ...DEFAULT_SHORTCUT_CONFIG };
    }
    assertOwnedRegularFile(metadata);

    let parsed: unknown;
    try {
      parsed = JSON.parse(await readFile(paths.file, "utf8"));
    } catch {
      return { ...DEFAULT_SHORTCUT_CONFIG };
    }

    try {
      return validateShortcutConfig(parsed, this.now);
    } catch {
      return { ...DEFAULT_SHORTCUT_CONFIG };
    }
  }

  public async set(input: DesktopShortcutInput): Promise<DesktopShortcutConfig> {
    const config = validateShortcutConfig(input, this.now);
    const paths = await this.resolveStorage(true);
    if (!paths) {
      throw new Error("Shortcut storage directory is invalid.");
    }

    const existing = await lstatOrMissing(paths.file);
    if (existing) {
      assertOwnedRegularFile(existing);
    }

    const temporary = join(paths.directory, `.desktop-shortcuts-${randomUUID()}.tmp`);
    let handle: Awaited<ReturnType<typeof open>> | undefined;
    try {
      handle = await open(temporary, "wx", 0o600);
      await handle.writeFile(`${JSON.stringify(config, null, 2)}\n`, "utf8");
      await handle.sync();
      await handle.close();
      handle = undefined;
      await rename(temporary, paths.file);
      await chmod(paths.file, 0o600);
      return config;
    } finally {
      if (handle) {
        await handle.close().catch(() => undefined);
      }
      await rm(temporary, { force: true }).catch(() => undefined);
    }
  }

  private async resolveStorage(createDirectory: boolean): Promise<StorePaths | undefined> {
    const rootMetadata = await lstatOrMissing(this.userDataDirectory);
    if (!rootMetadata) {
      if (!createDirectory) {
        return undefined;
      }
      await mkdir(this.userDataDirectory, { recursive: true, mode: 0o700 });
    } else {
      assertOwnedDirectory(rootMetadata);
    }

    const realRoot = await realpath(this.userDataDirectory);
    const directory = join(realRoot, storageDirectoryName);
    const dirMetadata = await lstatOrMissing(directory);
    if (!dirMetadata) {
      if (!createDirectory) {
        return undefined;
      }
      await mkdir(directory, { recursive: true, mode: 0o700 });
    } else {
      assertOwnedDirectory(dirMetadata);
      const realDirectory = await realpath(directory);
      if (!isWithinRoot(realRoot, realDirectory)) {
        throw new Error("Shortcut storage path escaped root directory.");
      }
    }

    await chmod(directory, 0o700).catch(() => undefined);
    return {
      root: realRoot,
      directory,
      file: join(directory, storageFileName)
    };
  }
}

async function lstatOrMissing(path: string): Promise<Stats | undefined> {
  try {
    return await lstat(path);
  } catch (reason) {
    if (reason && typeof reason === "object" && "code" in reason && reason.code === "ENOENT") {
      return undefined;
    }
    throw reason;
  }
}

function assertOwnedDirectory(stats: Stats): void {
  if (stats.isSymbolicLink() || !stats.isDirectory()) {
    throw new Error("Shortcut storage directory cannot be a symlink or file.");
  }
}

function assertOwnedRegularFile(stats: Stats): void {
  if (stats.isSymbolicLink() || !stats.isFile()) {
    throw new Error("Shortcut storage target must be a regular file.");
  }
}

function isWithinRoot(root: string, target: string): boolean {
  const rel = relative(root, target);
  return rel === "" || (!rel.startsWith("..") && !isAbsolute(rel));
}
