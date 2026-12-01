import { execFile } from "node:child_process";
import { once } from "node:events";
import { mkdtemp, realpath, rm, symlink, writeFile } from "node:fs/promises";
import { createServer } from "node:net";
import { dirname, join } from "node:path";
import { promisify } from "node:util";
import { PINNED_CODEX } from "./codex-restart-probe.mjs";
import { DEVICE_SHELL_ENVIRONMENT } from "./launchd-supervisor.mjs";
import { verifyCodexBinary } from "./preflight.mjs";

const exec = promisify(execFile);
const probe = `
  port=$1; allowed=$2; readable=$3; shift 3
  test -r "$readable" || exit 1
  if test -w "$allowed" || test -w "$readable"; then exit 1; fi
  for marker do
    if test -r "$marker" || test -w "$marker"; then exit 1; fi
  done
  result=$(/usr/bin/nc -vz -G 1 127.0.0.1 "$port" 2>&1) && exit 1
  case "$result" in *"Operation not permitted"*|*"Permission denied"*) printf VERIFIED ;; *) exit 1 ;; esac
`;

export async function verifyNativeWriteIsolation(options, isolation, signal) {
  if (process.platform !== "darwin" || !(await verifyCodexBinary(options.codexPath, PINNED_CODEX.sha256)).valid) return false;
  const { allowedRoot } = isolation.directories;
  const codexHome = isolation.runtimeEnvironment.CODEX_HOME;
  const owned = [];
  const makeDirectory = async (parent) => {
    const directory = await mkdtemp(join(parent, "phase9b-write-check-"));
    owned.push(directory);
    return directory;
  };
  const listener = createServer((socket) => socket.end());
  try {
    const work = await makeDirectory(isolation.root);
    const inside = await makeDirectory(allowedRoot);
    const readable = join(inside, "readable");
    const outside = join(work, "sibling");
    const sensitive = join(inside, ".env");
    const alias = join(inside, "sibling-link");
    const temp = join(await makeDirectory(await realpath("/tmp")), "marker");
    const varTemp = join(await makeDirectory(await realpath("/var/tmp")), "marker");
    for (const marker of [readable, outside, sensitive, temp, varTemp]) {
      await writeFile(marker, "phase9b", { mode: 0o600, flag: "wx" });
    }
    await symlink(outside, alias);

    // Use the policy and environment builders from the frozen, packaged Device Node.
    const toolsEnv = { PATH: options.path ?? process.env.PATH, LANG: "C.UTF-8",
      HOME: work, DOTNET_CLI_HOME: work, DOTNET_NOLOGO: "1", DOTNET_CLI_TELEMETRY_OPTOUT: "1" };
    const build = join(work, "bin");
    const tool = join(options.repositoryRoot, "eng/live/phase9b/native-write-profile/NativeWriteProfile.csproj");
    await exec("dotnet", ["build", tool, "-c", "Release", "--nologo", "--verbosity", "quiet", "-o", build,
      `-p:DeviceNodePackage=${dirname(options.deviceNodePath)}`, `-p:BaseIntermediateOutputPath=${work}/obj/`],
    { env: toolsEnv, signal, timeout: 45_000, maxBuffer: 64 * 1024 });
    const { stdout } = await exec(join(build, "NativeWriteProfile"), [allowedRoot, codexHome],
      { env: { ...toolsEnv, ...DEVICE_SHELL_ENVIRONMENT }, signal, timeout: 10_000, maxBuffer: 64 * 1024 });
    const { Id, CliConfigOverrides, Environment } = JSON.parse(stdout);
    if (!/^jarvis-task-[a-f0-9]{32}$/.test(Id) || !Array.isArray(CliConfigOverrides)
        || Object.keys(Environment).sort().join(",") !== "CODEX_HOME,LANG,PATH"
        || Environment.CODEX_HOME !== codexHome || Environment.PATH !== DEVICE_SHELL_ENVIRONMENT.PATH
        || Environment.LANG !== DEVICE_SHELL_ENVIRONMENT.LANG) return false;

    listener.listen(0, "127.0.0.1");
    await once(listener, "listening", { signal });
    const port = String(listener.address().port);
    await exec("/usr/bin/nc", ["-z", "-G", "1", "127.0.0.1", port], { signal, timeout: 4_000, env: toolsEnv });
    const result = await exec(options.codexPath, ["sandbox", "-P", Id, "-C", allowedRoot,
      ...CliConfigOverrides.flatMap((value) => ["-c", value]), "--", "/bin/sh", "-c", probe, "phase9b",
      port, allowedRoot, readable, outside, sensitive, alias, temp, varTemp],
    { cwd: allowedRoot, env: Environment, signal, timeout: 10_000, maxBuffer: 1024 });
    return result.stdout === "VERIFIED";
  } catch {
    return false;
  } finally {
    if (listener.listening) await new Promise((done) => listener.close(done));
    for (const directory of owned.reverse()) await rm(directory, { recursive: true, force: true });
  }
}
