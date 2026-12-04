import assert from "node:assert/strict";
import test from "node:test";
import {
  formatElapsedSeconds,
  formatMessageTimestamp,
  formatTurnDuration,
  messageStatusLabel
} from "./message-time.js";

test("formatMessageTimestamp formats same-day, same-year, different-year, and invalid timestamps", () => {
  const now = new Date(2026, 11, 3, 22, 15, 0).getTime();

  const sameDay = new Date(2026, 11, 3, 9, 4, 5).getTime();
  assert.equal(formatMessageTimestamp(sameDay, now), "09:04:05");

  const sameYearDifferentDay = new Date(2026, 10, 28, 14, 7, 9).getTime();
  assert.equal(formatMessageTimestamp(sameYearDifferentDay, now), "11-28 14:07:09");

  const differentYear = new Date(2025, 0, 2, 3, 4, 5).getTime();
  assert.equal(formatMessageTimestamp(differentYear, now), "2025-01-02 03:04:05");

  assert.equal(formatMessageTimestamp(null, now), "");
  assert.equal(formatMessageTimestamp(undefined, now), "");
  assert.equal(formatMessageTimestamp(0, now), "");
  assert.equal(formatMessageTimestamp(Number.NaN, now), "");
});

test("formatTurnDuration handles sub-second, seconds, minutes, and out-of-range inputs", () => {
  const base = 1_796_307_117_368;
  assert.equal(formatTurnDuration(base, base + 420), "<1s");
  assert.equal(formatTurnDuration(base, base + 4_250), "4.3s");
  assert.equal(formatTurnDuration(base, base + 65_000), "1m 5s");
  assert.equal(formatTurnDuration(base, base - 1), null);
  assert.equal(formatTurnDuration(base, base + 10 * 60 * 1000 + 1), null);
  assert.equal(formatTurnDuration(null, base), null);
  assert.equal(formatTurnDuration(base, null), null);
});

test("formatElapsedSeconds formats elapsed waiting seconds and minutes", () => {
  const start = 1_000_000;
  assert.equal(formatElapsedSeconds(start, start - 500), "0s");
  assert.equal(formatElapsedSeconds(start, start + 4_900), "4s");
  assert.equal(formatElapsedSeconds(start, start + 65_000), "1m 5s");
});

test("messageStatusLabel maps known statuses to Chinese labels", () => {
  assert.equal(messageStatusLabel("completed"), "已完成");
  assert.equal(messageStatusLabel("pending"), "发送中");
  assert.equal(messageStatusLabel("streaming"), "生成中");
  assert.equal(messageStatusLabel("interrupted"), "已中断");
  assert.equal(messageStatusLabel("failed"), "失败");
  assert.equal(messageStatusLabel("custom"), "custom");
});
