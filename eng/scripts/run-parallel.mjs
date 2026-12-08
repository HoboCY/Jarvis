import { spawn } from "node:child_process";

const commands = process.argv.slice(2);
if (commands.length === 0) {
  console.error("Usage: node eng/scripts/run-parallel.mjs <command1> [command2 ...]");
  process.exit(2);
}

function runCommand(command) {
  return new Promise((resolve, reject) => {
    const child = spawn(command, {
      env: process.env,
      shell: true,
      stdio: ["ignore", "pipe", "pipe"]
    });
    let stdout = "";
    let stderr = "";
    child.stdout.setEncoding("utf8");
    child.stderr.setEncoding("utf8");
    child.stdout.on("data", chunk => {
      stdout += chunk;
    });
    child.stderr.on("data", chunk => {
      stderr += chunk;
    });
    child.on("error", reject);
    child.on("close", (code, signal) => {
      if (stdout.length > 0) {
        process.stdout.write(stdout);
      }
      if (stderr.length > 0) {
        process.stderr.write(stderr);
      }
      resolve(code ?? (signal ? 1 : 0));
    });
  });
}

const codes = await Promise.all(commands.map(runCommand));
const failedCode = codes.find(code => code !== 0);
if (failedCode !== undefined) {
  process.exitCode = failedCode;
}
