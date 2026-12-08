import { strict as assert } from "node:assert";
import { test } from "node:test";
import {
  formatMobileActionPreview,
  MobileWorkspacePanelsClient,
  type MobilePanelsHttpSession
} from "./MobileWorkspacePanels";

test("formatMobileActionPreview formats scriptContent with secrets and falls back to JSON", () => {
  const scriptPreview = formatMobileActionPreview(JSON.stringify({
    runtimeKind: "python3",
    scriptContent: "print('hello')",
    requiredSecrets: ["GITHUB_TOKEN"]
  }));
  assert.equal(scriptPreview, "# Secrets: GITHUB_TOKEN\nprint('hello')");

  const jsonPreview = formatMobileActionPreview(JSON.stringify({ provider: "outlook", actionType: "archive" }));
  assert.ok(jsonPreview?.includes("\"provider\": \"outlook\""));
  assert.equal(formatMobileActionPreview(null), null);
});

test("MobileWorkspacePanelsClient calls expected backend endpoints", async () => {
  const calls: Array<{ method: string; path: string; body?: unknown }> = [];
  let seq = 0;

  const session: MobilePanelsHttpSession = {
    async getJson<T>(path: string): Promise<T> {
      calls.push({ method: "GET", path });
      if (path.startsWith("/api/v1/actions")) {
        return {
          items: [
            { id: "a1", actionKind: "skill.run", provider: "skill:demo", summary: "Run demo", status: "pending", payloadJson: "{}" },
            { id: "a2", actionKind: "email.archive", provider: "outlook", summary: "Done", status: "succeeded" }
          ]
        } as T;
      }
      if (path.startsWith("/api/v1/routines")) {
        return { items: [{ id: "r1", name: "晨间简报", actionKind: "dailyBriefing", scheduleKind: "daily", enabled: true }] } as T;
      }
      return { items: [{ id: "rem1", title: "DMIT 续费", status: "pending" }] } as T;
    },
    async postJson<T>(path: string, body: unknown): Promise<T> {
      calls.push({ method: "POST", path, body });
      return { id: "ok", succeeded: true, summary: "done" } as T;
    }
  };

  const client = new MobileWorkspacePanelsClient(session, () => `key-${++seq}`);

  const actions = await client.listPendingActions();
  assert.equal(actions.length, 1);
  assert.equal(actions[0]?.id, "a1");

  await client.approveAction("a1", true);
  assert.deepEqual(calls[1], { method: "POST", path: "/api/v1/actions/a1/approve", body: { trustSkill: true } });

  await client.rejectAction("a1");
  assert.equal(calls[2]?.path, "/api/v1/actions/a1/reject");

  const routines = await client.listRoutines();
  assert.equal(routines.length, 1);
  await client.runRoutineNow("r1");
  assert.equal(calls[4]?.path, "/api/v1/routines/r1/run-now");

  const reminders = await client.listReminders();
  assert.equal(reminders.length, 1);
  await client.completeReminder("rem1");
  await client.dismissReminder("rem1");
  assert.equal(calls[6]?.path, "/api/v1/reminders/rem1/complete");
  assert.equal(calls[7]?.path, "/api/v1/reminders/rem1/dismiss");

  await client.uploadAttachment({
    fileName: "photo.png",
    contentType: "image/png",
    base64Data: "abc",
    conversationId: "c1"
  });
  assert.equal(calls[8]?.path, "/api/v1/attachments");
});
