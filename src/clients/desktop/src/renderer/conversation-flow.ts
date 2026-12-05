import { projectDesktopActionFailure } from "./desktop-ipc.js";

export async function ensureConversation<T>(
  current: T | undefined,
  create: () => Promise<T | undefined>
): Promise<T | undefined> {
  return current ?? create();
}

export type ConversationRestoreResult<T> =
  | { status: "restored"; conversation: T }
  | { status: "created"; conversation: T }
  | { status: "retryable"; conversationId?: string };

export type ConversationSelectionSnapshot = {
  generation: number;
  bindingEpoch: number;
  conversationId: string;
};

export type RestoreSelectedConversationOptions<T> = {
  readSelection: () => Promise<unknown>;
  load: (conversationId: string) => Promise<T>;
  clear: () => Promise<void>;
  create: () => Promise<T | undefined>;
  isNotFound: (error: unknown) => boolean;
};

/**
 * Serializes renderer-owned selection writes and gives each conversation
 * operation a generation.  A late response from an older operation can then
 * be observed, but cannot change the active conversation or overwrite the
 * selection chosen by a newer operation.
 */
export class ConversationSelectionOperationCoordinator {
  private generation = 0;
  private bindingEpoch = 0;
  private activeConversationId: string | undefined;
  private boundConversationId: string | undefined;
  private persistedConversationId: string | undefined;
  private selectionMutation: Promise<void> = Promise.resolve();
  private latestOperation: Promise<unknown> | undefined;

  public get currentGeneration(): number {
    return this.generation;
  }

  public begin(): number {
    this.generation++;
    return this.generation;
  }

  public isCurrent(generation: number): boolean {
    return this.generation === generation;
  }

  public capture(conversationId: string): ConversationSelectionSnapshot {
    return {
      generation: this.generation,
      bindingEpoch: this.bindingEpoch,
      conversationId
    };
  }

  public owns(
    snapshot: ConversationSelectionSnapshot,
    activeConversationId: string | undefined,
    shutdownStarted: boolean
  ): boolean {
    return !shutdownStarted
      && snapshot.bindingEpoch === this.bindingEpoch
      && this.activeConversationId === snapshot.conversationId
      && activeConversationId === snapshot.conversationId;
  }

  public markActive(conversationId: string, generation?: number): boolean {
    if (generation !== undefined && !this.isCurrent(generation)) {
      return false;
    }
    if (this.activeConversationId !== conversationId) {
      this.persistedConversationId = undefined;
    }
    this.activeConversationId = conversationId;
    return true;
  }

  public isPersisted(conversationId: string): boolean {
    return this.activeConversationId === conversationId
      && this.persistedConversationId === conversationId;
  }

  public async persist(
    generation: number,
    conversationId: string,
    write: () => Promise<unknown>
  ): Promise<boolean> {
    const mutation = this.selectionMutation
      .catch(() => undefined)
      .then(async () => {
        if (!this.isCurrent(generation) || this.activeConversationId !== conversationId) {
          return false;
        }
        await write();
        if (!this.isCurrent(generation) || this.activeConversationId !== conversationId) {
          return false;
        }
        this.persistedConversationId = conversationId;
        this.commitBinding(conversationId);
        return true;
      });
    this.selectionMutation = mutation.then(() => undefined, () => undefined);
    return await mutation;
  }

  public async clear(
    generation: number,
    clearSelection: () => Promise<void>
  ): Promise<boolean> {
    const mutation = this.selectionMutation
      .catch(() => undefined)
      .then(async () => {
        if (!this.isCurrent(generation)) {
          return false;
        }
        await clearSelection();
        if (!this.isCurrent(generation)) {
          return false;
        }
        this.persistedConversationId = undefined;
        return true;
      });
    this.selectionMutation = mutation.then(() => undefined, () => undefined);
    return await mutation;
  }

  public track<T>(operation: () => Promise<T>): Promise<T> {
    const tracked = Promise.resolve().then(operation);
    this.latestOperation = tracked;
    return tracked;
  }

  public async waitForLatest(): Promise<void> {
    let observed: Promise<unknown> | undefined;
    while (this.latestOperation !== undefined && this.latestOperation !== observed) {
      observed = this.latestOperation;
      await observed.catch(() => undefined);
    }
  }

  public markPersisted(conversationId: string, generation?: number): boolean {
    if (generation !== undefined && !this.isCurrent(generation)) {
      return false;
    }
    if (this.activeConversationId !== conversationId) {
      return false;
    }
    this.persistedConversationId = conversationId;
    this.commitBinding(conversationId);
    return true;
  }

  public resetActive(generation?: number): boolean {
    if (generation !== undefined && !this.isCurrent(generation)) {
      return false;
    }
    this.activeConversationId = undefined;
    this.persistedConversationId = undefined;
    if (this.boundConversationId !== undefined) {
      this.bindingEpoch++;
      this.boundConversationId = undefined;
    }
    return true;
  }

  private commitBinding(conversationId: string): void {
    if (this.boundConversationId === conversationId) {
      return;
    }
    this.bindingEpoch++;
    this.boundConversationId = conversationId;
  }
}

const conversationIdPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
const updatedAtPattern = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

export async function restoreSelectedConversation<T>({
  readSelection,
  load,
  clear,
  create,
  isNotFound
}: RestoreSelectedConversationOptions<T>): Promise<ConversationRestoreResult<T>> {
  const conversationId = selectedConversationId(await readSelection());
  if (!conversationId) {
    const conversation = await create();
    return conversation ? { status: "created", conversation } : { status: "retryable" };
  }

  try {
    return { status: "restored", conversation: await load(conversationId) };
  } catch (error) {
    if (!isNotFound(error)) {
      return { status: "retryable", conversationId };
    }
    try {
      await clear();
    } catch {
      return { status: "retryable", conversationId };
    }
    const conversation = await create();
    return conversation
      ? { status: "created", conversation }
      : { status: "retryable" };
  }
}

function selectedConversationId(value: unknown): string | undefined {
  if (value === null || value === undefined) {
    return undefined;
  }
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new Error("Stored conversation selection is invalid.");
  }
  const item = value as Record<string, unknown>;
  if (Object.keys(item).sort().join(",") !== "conversationId,schemaVersion,updatedAt"
    || item.schemaVersion !== 1
    || typeof item.conversationId !== "string"
    || !conversationIdPattern.test(item.conversationId)
    || typeof item.updatedAt !== "string"
    || !updatedAtPattern.test(item.updatedAt)
    || !Number.isFinite(Date.parse(item.updatedAt))) {
    throw new Error("Stored conversation selection is invalid.");
  }
  return item.conversationId;
}

export function startupConversationErrorMessage(
  reason: unknown,
  backendConnectionError?: string
): string {
  const code = reason === undefined
    ? "unknown"
    : projectDesktopActionFailure(reason).code;

  switch (code) {
    case "not_configured":
      if (backendConnectionError && /decrypt|keychain|credential/i.test(backendConnectionError)) {
        return "本地凭据无法解密（Keychain 权限受限或应用签名不匹配），请启动已打包的 Jarvis.app 或使用 JARVIS_LOCAL_BEARER 重新初始化。";
      }
      return "尚未配置本地后端鉴权凭据（JARVIS_LOCAL_BEARER），请使用 JARVIS_LOCAL_BEARER 启动一次或运行已配对的 Jarvis.app。";
    case "unauthorized":
      return "本地后端鉴权失败（401），请确认 JARVIS_LOCAL_BEARER 与 Jarvis.Api 的 Authentication:BearerToken 一致。";
    case "forbidden":
      return "本地后端拒绝访问（403），请检查当前本地凭据配置。";
    case "backend_unavailable":
      return "无法连接到本地后端（127.0.0.1:5004），请确认 Jarvis.Api 已启动并监听 5004 端口。";
    case "network_unavailable":
      return "本地网络连接异常，请检查本机网络或 127.0.0.1:5004 端口后重试。";
    case "timeout":
      return "连接本地后端超时，请确认 Jarvis.Api 响应正常后重试。";
    default:
      return "会话暂时不可用，请稍后重试。";
  }
}

export type ReplyStream = { conversationId: string; messageId: string; text: string };

/**
 * Folds a `message.assistant.delta` payload into the reply being streamed. Fragments are only a preview:
 * a malformed one is ignored, and the conversation loaded after the turn stays the truth.
 * Voice turns are skipped because the thinking bubble belongs to a typed turn.
 */
export function appendReplyFragment(current: ReplyStream | undefined, payload: unknown): ReplyStream | undefined {
  const { conversationId, messageId, text, voiceTurn } = (payload ?? {}) as Record<string, unknown>;
  if (typeof conversationId !== "string" || typeof messageId !== "string" || typeof text !== "string" || voiceTurn === true) {
    return current;
  }
  return { conversationId, messageId, text: current?.messageId === messageId ? current.text + text : text };
}
