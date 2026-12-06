import type { DesktopRealtimeWakeAcknowledgementPlayer } from "./realtime.js";

export const wakeAcknowledgementText = "我在" as const;

const wakeAcknowledgementTimeoutMs = 3_000;
const wakeAcknowledgementPostSpeechDelayMs = 220;

type SpeechSynthesisBoundary = Pick<SpeechSynthesis, "speak" | "cancel">;
type SpeechSynthesisUtteranceFactory = (text: string) => SpeechSynthesisUtterance;

function defaultSpeechSynthesis(): SpeechSynthesis | undefined {
  return typeof speechSynthesis === "undefined" ? undefined : speechSynthesis;
}

function defaultUtteranceFactory(text: string): SpeechSynthesisUtterance {
  if (typeof SpeechSynthesisUtterance === "undefined") {
    throw new Error("Speech synthesis is unavailable.");
  }
  return new SpeechSynthesisUtterance(text);
}

export function createBrowserWakeAcknowledgementPlayer(
  speech: SpeechSynthesisBoundary | undefined = defaultSpeechSynthesis(),
  createUtterance: SpeechSynthesisUtteranceFactory = defaultUtteranceFactory,
  timeoutMs = wakeAcknowledgementTimeoutMs,
  postSpeechDelayMs = wakeAcknowledgementPostSpeechDelayMs
): DesktopRealtimeWakeAcknowledgementPlayer {
  let cancelActivePlayback: (() => void) | undefined;

  return {
    play: () => {
      if (!speech) {
        return Promise.resolve();
      }

      let utterance: SpeechSynthesisUtterance;
      try {
        utterance = createUtterance(wakeAcknowledgementText);
      } catch {
        return Promise.resolve();
      }

      return new Promise<void>(resolve => {
        let settled = false;
        let activeUtterance: SpeechSynthesisUtterance | undefined = utterance;
        let postSpeechTimer: ReturnType<typeof setTimeout> | undefined;
        const finish = (): void => {
          if (settled) {
            return;
          }
          settled = true;
          activeUtterance = undefined;
          cancelActivePlayback = undefined;
          clearTimeout(timeout);
          if (postSpeechTimer !== undefined) {
            clearTimeout(postSpeechTimer);
            postSpeechTimer = undefined;
          }
          resolve();
        };
        const schedulePostSpeechFinish = (): void => {
          clearTimeout(timeout);
          if (postSpeechDelayMs > 0) {
            postSpeechTimer ??= setTimeout(finish, postSpeechDelayMs);
          } else {
            finish();
          }
        };
        const cancelSpeech = (): void => {
          try {
            speech.cancel();
          } catch {
            // A failed cancellation must not strand the wake turn.
          }
        };
        const cancel = (): void => {
          cancelSpeech();
          finish();
        };
        cancelActivePlayback = cancel;
        const timeout = setTimeout(() => {
          cancelSpeech();
          schedulePostSpeechFinish();
        }, Math.max(1, timeoutMs));

        activeUtterance.lang = "zh-CN";
        activeUtterance.rate = 1;
        activeUtterance.volume = 1;
        activeUtterance.onend = schedulePostSpeechFinish;
        activeUtterance.onerror = finish;

        try {
          speech.speak(activeUtterance);
        } catch {
          finish();
        }
      });
    },
    cancel: () => {
      cancelActivePlayback?.();
    }
  };
}
