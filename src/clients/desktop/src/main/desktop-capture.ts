export const MAX_CAPTURE_DIMENSION = 1920;
export const MAX_IMAGE_BYTES = 8 * 1024 * 1024;
export const MAX_CLIPBOARD_TEXT_CHARS = 20_000;

export type BoundedSize = {
  width: number;
  height: number;
};

export interface CaptureImageLike {
  isEmpty(): boolean;
  getSize(): { width: number; height: number };
  resize(options: { width?: number; height?: number; quality?: "good" | "better" | "best" }): CaptureImageLike;
  toPNG(): Buffer;
}

export interface ClipboardReaderLike {
  readImage(): CaptureImageLike | Promise<CaptureImageLike>;
  readText(): string | Promise<string>;
}

export type ClipboardPayloadResult =
  | {
    kind: "image";
    fileName: string;
    contentType: "image/png";
    base64Data: string;
    width: number;
    height: number;
    text?: string;
  }
  | {
    kind: "text";
    text: string;
  }
  | {
    kind: "empty";
  };

export interface DesktopCapturerSourceLike {
  id: string;
  name: string;
  display_id?: string;
  thumbnail: CaptureImageLike;
}

export interface DesktopCapturerLike {
  getSources(options: {
    types: Array<"window" | "screen">;
    thumbnailSize: { width: number; height: number };
    fetchWindowIcons?: boolean;
  }): Promise<DesktopCapturerSourceLike[]>;
}

export type CaptureErrorCode =
  | "screen_permission_denied"
  | "no_source"
  | "empty_capture"
  | "capture_failed";

export type CaptureScreenResult =
  | {
    ok: true;
    fileName: string;
    contentType: "image/png";
    base64Data: string;
    width: number;
    height: number;
    sourceName: string;
  }
  | {
    ok: false;
    errorCode: CaptureErrorCode;
  };

export type CaptureSourceSummary = {
  id: string;
  name: string;
  kind: "screen" | "window";
  thumbnailDataUrl: string;
};

export function computeBoundedCaptureSize(
  width: number,
  height: number,
  scaleFactor = 1,
  maxDimension = MAX_CAPTURE_DIMENSION
): BoundedSize {
  const safeScale = Number.isFinite(scaleFactor) && scaleFactor > 0 ? scaleFactor : 1;
  const rawW = Math.max(1, Math.round((Number.isFinite(width) && width > 0 ? width : 1440) * safeScale));
  const rawH = Math.max(1, Math.round((Number.isFinite(height) && height > 0 ? height : 900) * safeScale));
  const longest = Math.max(rawW, rawH);

  let targetW = rawW;
  let targetH = rawH;
  if (longest > maxDimension) {
    const ratio = maxDimension / longest;
    targetW = Math.round(rawW * ratio);
    targetH = Math.round(rawH * ratio);
  }

  return {
    width: Math.max(320, targetW),
    height: Math.max(200, targetH)
  };
}

export function isSelfCaptureWindow(name: string): boolean {
  if (typeof name !== "string") {
    return false;
  }
  const normalized = name.trim().toLowerCase();
  return normalized === "jarvis" || normalized.includes("jarvis notification");
}

export function buildCaptureFileName(prefix: string, now: Date = new Date()): string {
  const cleanPrefix = prefix.replace(/[^a-z0-9_-]+/gi, "-").replace(/^-+|-+$/g, "") || "capture";
  const iso = now.toISOString().replace(/[:.]/g, "-").slice(0, 19);
  return `${cleanPrefix}-${iso}.png`;
}

function encodeImageWithCap(image: CaptureImageLike, maxDimension = MAX_CAPTURE_DIMENSION): {
  png: Buffer;
  width: number;
  height: number;
} | null {
  if (image.isEmpty()) {
    return null;
  }

  let working = image;
  let size = working.getSize();
  const longest = Math.max(size.width, size.height);
  if (longest > maxDimension && size.width > 0 && size.height > 0) {
    const ratio = maxDimension / longest;
    working = working.resize({
      width: Math.max(1, Math.round(size.width * ratio)),
      height: Math.max(1, Math.round(size.height * ratio)),
      quality: "better"
    });
    size = working.getSize();
  }

  let png = working.toPNG();
  if (png.byteLength > MAX_IMAGE_BYTES && size.width > 640 && size.height > 360) {
    working = working.resize({
      width: Math.max(640, Math.round(size.width * 0.7)),
      height: Math.max(360, Math.round(size.height * 0.7)),
      quality: "good"
    });
    size = working.getSize();
    png = working.toPNG();
  }

  if (png.byteLength === 0 || png.byteLength > MAX_IMAGE_BYTES) {
    return null;
  }

  return { png, width: size.width, height: size.height };
}

export async function readClipboardPayload(
  reader: ClipboardReaderLike,
  now: () => Date = () => new Date()
): Promise<ClipboardPayloadResult> {
  const rawImage = await Promise.resolve(reader.readImage());
  const rawText = await Promise.resolve(reader.readText());
  const normalizedText = typeof rawText === "string"
    ? rawText.slice(0, MAX_CLIPBOARD_TEXT_CHARS)
    : "";

  const encoded = encodeImageWithCap(rawImage);
  if (encoded) {
    return {
      kind: "image",
      fileName: buildCaptureFileName("clipboard", now()),
      contentType: "image/png",
      base64Data: `data:image/png;base64,${encoded.png.toString("base64")}`,
      width: encoded.width,
      height: encoded.height,
      ...(normalizedText.trim().length > 0 ? { text: normalizedText } : {})
    };
  }

  if (normalizedText.trim().length > 0) {
    return {
      kind: "text",
      text: normalizedText
    };
  }

  return { kind: "empty" };
}

export async function listDesktopCaptureSources(
  capturer: DesktopCapturerLike,
  permissionStatus: string
): Promise<{
  ok: true;
  sources: CaptureSourceSummary[];
} | {
  ok: false;
  errorCode: CaptureErrorCode;
}> {
  if (permissionStatus === "denied" || permissionStatus === "restricted") {
    return { ok: false, errorCode: "screen_permission_denied" };
  }

  try {
    const rawSources = await capturer.getSources({
      types: ["screen", "window"],
      thumbnailSize: { width: 400, height: 250 },
      fetchWindowIcons: false
    });
    const sources: CaptureSourceSummary[] = [];
    for (const src of rawSources) {
      if (src.thumbnail.isEmpty()) {
        continue;
      }
      const isScreen = src.id.startsWith("screen:");
      if (!isScreen && isSelfCaptureWindow(src.name)) {
        continue;
      }
      const png = src.thumbnail.toPNG();
      if (png.byteLength === 0) {
        continue;
      }
      sources.push({
        id: src.id,
        name: src.name,
        kind: isScreen ? "screen" : "window",
        thumbnailDataUrl: `data:image/png;base64,${png.toString("base64")}`
      });
    }
    return { ok: true, sources };
  } catch {
    return { ok: false, errorCode: "capture_failed" };
  }
}

export async function captureDesktopSource(
  capturer: DesktopCapturerLike,
  options: {
    permissionStatus: string;
    sourceId?: string;
    displayId?: string;
    thumbnailSize?: BoundedSize;
    now?: () => Date;
  }
): Promise<CaptureScreenResult> {
  if (options.permissionStatus === "denied" || options.permissionStatus === "restricted") {
    return { ok: false, errorCode: "screen_permission_denied" };
  }

  const targetSize = options.thumbnailSize ?? computeBoundedCaptureSize(1920, 1080, 1);
  const types: Array<"window" | "screen"> = options.sourceId?.startsWith("window:")
    ? ["window"]
    : options.sourceId
      ? ["screen", "window"]
      : ["screen"];

  try {
    const sources = await capturer.getSources({
      types,
      thumbnailSize: targetSize,
      fetchWindowIcons: false
    });
    if (sources.length === 0) {
      return { ok: false, errorCode: "no_source" };
    }

    let chosen: DesktopCapturerSourceLike | undefined;
    if (options.sourceId) {
      chosen = sources.find(s => s.id === options.sourceId);
    } else if (options.displayId) {
      chosen = sources.find(s => s.display_id === options.displayId) ?? sources[0];
    } else {
      chosen = sources[0];
    }

    if (!chosen) {
      return { ok: false, errorCode: "no_source" };
    }

    const encoded = encodeImageWithCap(chosen.thumbnail);
    if (!encoded) {
      return { ok: false, errorCode: "empty_capture" };
    }

    const nowFn = options.now ?? (() => new Date());
    return {
      ok: true,
      fileName: buildCaptureFileName("screenshot", nowFn()),
      contentType: "image/png",
      base64Data: `data:image/png;base64,${encoded.png.toString("base64")}`,
      width: encoded.width,
      height: encoded.height,
      sourceName: chosen.name
    };
  } catch {
    return { ok: false, errorCode: "capture_failed" };
  }
}
