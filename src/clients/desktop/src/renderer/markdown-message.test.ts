import assert from "node:assert/strict";
import test from "node:test";
import { parseMarkdownBlocks } from "./MarkdownMessage.js";

test("parseMarkdownBlocks parses headings, lists, checkboxes, quotes, code blocks, and tables", () => {
  const input = [
    "### 邮件整理报告",
    "",
    "共检查 **2** 个邮箱。",
    "",
    "- [ ] 回复合同确认邮件",
    "- [x] 已归档促销邮件",
    "",
    "> 注意：有一封今天 18:00 截止",
    "",
    "| 邮箱 | 主题 | 优先级 |",
    "| --- | --- | --- |",
    "| Outlook | 项目评审 | 高 |",
    "| Gmail | 账单通知 | 中 |",
    "",
    "```json",
    '{"ok": true}',
    "```"
  ].join("\n");

  const blocks = parseMarkdownBlocks(input);
  assert.equal(blocks.length, 6);
  assert.deepEqual(blocks[0], { kind: "heading", level: 3, text: "邮件整理报告" });
  assert.deepEqual(blocks[1], { kind: "paragraph", lines: ["共检查 **2** 个邮箱。"] });
  assert.deepEqual(blocks[2], {
    kind: "list",
    ordered: false,
    items: [
      { text: "回复合同确认邮件", checked: false },
      { text: "已归档促销邮件", checked: true }
    ]
  });
  assert.deepEqual(blocks[3], { kind: "blockquote", lines: ["注意：有一封今天 18:00 截止"] });
  assert.deepEqual(blocks[4], {
    kind: "table",
    headers: ["邮箱", "主题", "优先级"],
    rows: [
      ["Outlook", "项目评审", "高"],
      ["Gmail", "账单通知", "中"]
    ]
  });
  assert.deepEqual(blocks[5], { kind: "code", language: "json", content: '{"ok": true}' });
});
