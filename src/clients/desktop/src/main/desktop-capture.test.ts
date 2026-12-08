import { strict as assert } from "node:assert";
import { test } from "node:test";
import {
  captureDesktopSource,
  computeBoundedCaptureSize,
  isSelfCaptureWindow,
  listDesktopCaptureSources,
  readClipboardPayload,
  type CaptureImageLike
} from "./desktop-capture.js";

function createFakeImage(options: {
  empty?: boolean;
  width?: number;
  height?: number;
  pngBytes?: Buffer;
}): CaptureImageLike {
  const width = options.width ?? 800;
  const height = options.height ?? 600;
  const pngBytes = options.pngBytes ?? Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);
  return {
    isEmpty: () => Boolean(options.empty),
    getSize: () => ({ width, height }),
    resize: target => createFakeImage({
      width: target.width ?? width,
      height: target.height ?? height,
      pngBytes
    }),
    toPNG: () => pngBytes
  };
}

test("computeBoundedCaptureSize caps longest side at 1920 while preserving aspect ratio", () => {
  assert.deepEqual(computeBoundedCaptureSize(1920, 1080, 2), { width: 1920, height: 1080 });
  assert.deepEqual(computeBoundedCaptureSize(1440, 900, 1), { width: 1440, height: 900 });
  assert.deepEqual(computeBoundedCaptureSize(100, 50, 1), { width: 320, height: 200 });
});

test("readClipboardPayload prioritizes image (resizing oversized images) and falls back to text", async () => {
  let resizedToWidth: number | undefined;
  const largeImage: CaptureImageLike = {
    isEmpty: () => false,
    getSize: () => ({ width: 3840, height: 2160 }),
    resize: target => {
      resizedToWidth = target.width;
      return createFakeImage({ width: target.width ?? 1920, height: target.height ?? 1080 });
    },
    toPNG: () => Buffer.from([137, 80, 78, 71])
  };

  const imgResult = await readClipboardPayload({
    readImage: () => largeImage,
    readText: () => "ignored unless text attached"
  }, () => new Date("2030-01-10T09:00:00.000Z"));
  assert.equal(imgResult.kind, "image");
  assert.equal(resizedToWidth, 1920);
  if (imgResult.kind === "image") {
    assert.equal(imgResult.width, 1920);
    assert.ok(imgResult.base64Data.startsWith("data:image/png;base64,"));
  }

  const textResult = await readClipboardPayload({
    readImage: () => createFakeImage({ empty: true }),
    readText: () => "  hello clipboard  "
  });
  assert.deepEqual(textResult, { kind: "text", text: "  hello clipboard  " });

  const emptyResult = await readClipboardPayload({
    readImage: () => createFakeImage({ empty: true }),
    readText: () => "   "
  });
  assert.deepEqual(emptyResult, { kind: "empty" });
});

test("captureDesktopSource and listDesktopCaptureSources enforce screen permission and filter self windows", async () => {
  const denied = await captureDesktopSource({
    getSources: async () => []
  }, { permissionStatus: "denied" });
  assert.deepEqual(denied, { ok: false, errorCode: "screen_permission_denied" });

  const capturer = {
    getSources: async () => [
      { id: "screen:1:0", name: "Built-in Display", display_id: "1", thumbnail: createFakeImage({ width: 1280, height: 800 }) },
      { id: "window:10:0", name: "Jarvis", thumbnail: createFakeImage({ width: 800, height: 600 }) },
      { id: "window:11:0", name: "VS Code", thumbnail: createFakeImage({ width: 1000, height: 700 }) }
    ]
  };

  assert.equal(isSelfCaptureWindow("Jarvis"), true);
  assert.equal(isSelfCaptureWindow("Jarvis Notification"), true);
  assert.equal(isSelfCaptureWindow("VS Code"), false);

  const listed = await listDesktopCaptureSources(capturer, "granted");
  assert.equal(listed.ok, true);
  if (listed.ok) {
    assert.equal(listed.sources.length, 2);
    assert.ok(listed.sources.every(s => s.name !== "Jarvis"));
  }

  const captured = await captureDesktopSource(capturer, {
    permissionStatus: "granted",
    sourceId: "window:11:0",
    now: () => new Date("2030-01-10T09:05:00.000Z")
  });
  assert.equal(captured.ok, true);
  if (captured.ok) {
    assert.equal(captured.sourceName, "VS Code");
    assert.ok(captured.base64Data.startsWith("data:image/png;base64,"));
  }
});
