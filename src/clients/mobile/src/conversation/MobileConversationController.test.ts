import { strict as assert } from "node:assert";
import { test } from "node:test";
import { MobileConversationController, type MobileConversationBackend } from "./MobileConversationController.js";

class FakeConversationBackend implements MobileConversationBackend {
  public readonly persisted: { conversationId: string; request: unknown; idempotencyKey: string }[] = [];
  public fail = false;

  async createConversation(): Promise<{ id: string }> {
    return { id: "00000000-0000-7000-8000-000000000010" };
  }

  async getConversation(conversationId: string): Promise<{ id: string }> {
    return { id: conversationId };
  }

  async sendTextTurn(conversationId: string, request: unknown, idempotencyKey: string): Promise<{ assistantText: string }> {
    if (this.fail) {
      throw new Error("persist failed");
    }
    this.persisted.push({ conversationId, request, idempotencyKey });
    return { assistantText: "你好。" };
  }
}

test("MobileConversationController sends typed input to the backend Agent in the open conversation", async () => {
  const backend = new FakeConversationBackend();
  const controller = new MobileConversationController(backend, () => "typed-key-1");
  await controller.open();
  assert.deepEqual(await controller.sendTyped(" hello ", "desktop"), { assistantText: "你好。" });
  assert.equal(controller.conversationId, "00000000-0000-7000-8000-000000000010");
  assert.deepEqual(backend.persisted, [{
    conversationId: controller.conversationId,
    request: {
      clientRequestId: "typed-key-1",
      text: "hello",
      preferredDeviceId: "desktop"
    },
    idempotencyKey: "typed-key-1"
  }]);
});

test("MobileConversationController reports a backend failure to the caller", async () => {
  const backend = new FakeConversationBackend();
  backend.fail = true;
  const controller = new MobileConversationController(backend, () => "typed-key-2");
  await controller.open("00000000-0000-7000-8000-000000000012");

  await assert.rejects(controller.sendTyped("hello"), /persist failed/);
  assert.deepEqual(backend.persisted, []);
});

test("MobileConversationController holds reply-update refreshes while its own typed turn is in flight", async () => {
  const backend = new FakeConversationBackend();
  let duringTurn: boolean[] = [];
  const controller = new MobileConversationController(backend, () => "typed-key-3");
  const id = (await controller.open()).id;
  backend.sendTextTurn = async () => {
    duringTurn = [
      controller.shouldRefreshOn({ conversationId: id, voiceTurn: false }),
      controller.shouldRefreshOn({ conversationId: id, voiceTurn: true })
    ];
    throw new Error("502");
  };

  assert.equal(controller.shouldRefreshOn({ conversationId: id, voiceTurn: false }), true);
  assert.equal(controller.shouldRefreshOn({ conversationId: "another-conversation", voiceTurn: false }), false);
  await assert.rejects(controller.sendTyped("hello"), /502/);
  assert.deepEqual(duringTurn, [false, true]);
  assert.equal(controller.shouldRefreshOn({ conversationId: id, voiceTurn: false }), true);
});

test("MobileConversationController forwards attachmentIds and allows attachment-only send", async () => {
  const backend = new FakeConversationBackend();
  const controller = new MobileConversationController(backend, () => "typed-key-4");
  const conv = await controller.open("00000000-0000-7000-8000-000000000015");

  await controller.sendTyped("   ", "desktop", ["00000000-0000-7000-8000-000000000099"]);
  assert.equal(backend.persisted.length, 1);
  assert.equal(backend.persisted[0]?.conversationId, conv.id);
  assert.deepEqual(backend.persisted[0]?.request, {
    clientRequestId: "typed-key-4",
    text: "请分析这个附件，说明关键信息并给出处理建议。",
    preferredDeviceId: "desktop",
    attachmentIds: ["00000000-0000-7000-8000-000000000099"]
  });
});
