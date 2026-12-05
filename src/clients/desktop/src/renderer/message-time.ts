const MAX_TURN_DURATION_MS = 10 * 60 * 1000;

function pad2(value: number): string {
  return String(value).padStart(2, "0");
}

export function formatMessageTimestamp(
  epochMs: number | null | undefined,
  nowMs: number = Date.now()
): string {
  if (typeof epochMs !== "number" || !Number.isFinite(epochMs) || epochMs <= 0) {
    return "";
  }

  const date = new Date(epochMs);
  const now = new Date(nowMs);

  const hhmmss = `${pad2(date.getHours())}:${pad2(date.getMinutes())}:${pad2(date.getSeconds())}`;
  const sameYear = date.getFullYear() === now.getFullYear();
  const sameDay = sameYear
    && date.getMonth() === now.getMonth()
    && date.getDate() === now.getDate();

  if (sameDay) {
    return hhmmss;
  }

  const monthDay = `${pad2(date.getMonth() + 1)}-${pad2(date.getDate())}`;
  if (sameYear) {
    return `${monthDay} ${hhmmss}`;
  }

  return `${date.getFullYear()}-${monthDay} ${hhmmss}`;
}

export function formatTurnDuration(
  userSentMs: number | null | undefined,
  assistantDoneMs: number | null | undefined
): string | null {
  if (
    typeof userSentMs !== "number" || !Number.isFinite(userSentMs) || userSentMs <= 0
    || typeof assistantDoneMs !== "number" || !Number.isFinite(assistantDoneMs) || assistantDoneMs <= 0
  ) {
    return null;
  }

  const deltaMs = assistantDoneMs - userSentMs;
  if (deltaMs < 0 || deltaMs > MAX_TURN_DURATION_MS) {
    return null;
  }

  if (deltaMs < 1000) {
    return "<1s";
  }

  if (deltaMs < 60_000) {
    return `${(deltaMs / 1000).toFixed(1)}s`;
  }

  const totalSeconds = Math.round(deltaMs / 1000);
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  return `${minutes}m ${seconds}s`;
}

export function formatElapsedSeconds(startedAtMs: number, nowMs: number): string {
  const totalSeconds = Math.max(0, Math.floor((nowMs - startedAtMs) / 1000));
  if (totalSeconds < 60) {
    return `${totalSeconds}s`;
  }

  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  return `${minutes}m ${seconds}s`;
}

export function messageStatusLabel(status: string): string {
  switch (status.toLowerCase()) {
    case "completed": return "已完成";
    case "pending": return "发送中";
    case "streaming": return "生成中";
    case "waitingfortasks": return "后台任务执行中";
    case "interrupted": return "已中断";
    case "failed": return "失败";
    default: return status;
  }
}
