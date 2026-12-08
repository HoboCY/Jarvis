import { strict as assert } from "node:assert";
import { test } from "node:test";
import { shouldAutoAttachScreenForVoice } from "./voice-screen-intent.js";

test("shouldAutoAttachScreenForVoice detects explicit screen inspection requests", () => {
  assert.equal(shouldAutoAttachScreenForVoice("帮我看看我屏幕上这个报错怎么修"), true);
  assert.equal(shouldAutoAttachScreenForVoice("截屏看看当前窗口"), true);
  assert.equal(shouldAutoAttachScreenForVoice("帮我看下当前页面哪里不对"), true);
  assert.equal(shouldAutoAttachScreenForVoice("look at my screen and explain this error"), true);
  assert.equal(shouldAutoAttachScreenForVoice("what's on my screen right now?"), true);
});

test("shouldAutoAttachScreenForVoice ignores normal non-visual requests", () => {
  assert.equal(shouldAutoAttachScreenForVoice("整理一下未读邮件"), false);
  assert.equal(shouldAutoAttachScreenForVoice("把屏幕亮度调低"), false);
  assert.equal(shouldAutoAttachScreenForVoice("今天有什么日程"), false);
  assert.equal(shouldAutoAttachScreenForVoice("批准执行刚才那个脚本"), false);
  assert.equal(shouldAutoAttachScreenForVoice(""), false);
});
