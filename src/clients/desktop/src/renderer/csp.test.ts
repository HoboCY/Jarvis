import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";

const html = readFileSync(new URL("./index.html", import.meta.url), "utf8");

test("Desktop CSP allows Realtime WebRTC calls to official OpenAI origins only", () => {
  const policy = html.match(/content="([^"]*connect-src[^"]*)"/)?.[1];

  assert.ok(policy, "Renderer Content-Security-Policy is missing.");
  assert.match(policy, /connect-src[^;]*https:\/\/api\.openai\.com(?:\s|;)/);
  assert.match(policy, /connect-src[^;]*wss:\/\/api\.openai\.com(?:\s|;)/);
  assert.doesNotMatch(policy, /openai\.azure\.com/);
});

test("Desktop CSP keeps local wake-word native code outside the renderer", () => {
  const policy = html.match(/content="([^"]*connect-src[^"]*)"/)?.[1];

  assert.ok(policy, "Renderer Content-Security-Policy is missing.");
  assert.match(policy, /script-src 'self';/);
  assert.match(policy, /worker-src 'self';/);
  assert.doesNotMatch(policy, /script-src[^;]*blob:/);
  assert.doesNotMatch(policy, /script-src[^;]*'wasm-unsafe-eval'/);
  assert.doesNotMatch(policy, /script-src[^;]*'unsafe-eval'/);
  assert.doesNotMatch(policy, /script-src[^;]*https?:/);
  assert.doesNotMatch(policy, /worker-src[^;]*https?:/);
});

test("Desktop CSP permits local data/blob images for attachment previews only", () => {
  const policy = html.match(/content="([^"]*img-src[^"]*)"/)?.[1];

  assert.ok(policy, "Renderer CSP img-src directive is missing.");
  assert.match(policy, /img-src 'self' data: blob:;/);
  assert.doesNotMatch(policy, /img-src[^;]*https?:/);
});
