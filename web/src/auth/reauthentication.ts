// The question an administrator's change is refused with (401 `reauthentication-required`, roadmap 1.5 PR 7b; D19, CJIS
// IA-11): the password was given too long ago. api/client.ts asks here and holds the refused request; the prompt
// (layout/ReauthenticatePrompt.tsx) answers; client.ts then sends the same request again, or gives up with nothing changed.
// Kept outside React, as sessionEvents.ts is, so the HTTP client can use it. The password never passes through here.
import { useSyncExternalStore } from 'react';

/** `unavailable`: no prompt is on show to ask with (a page outside the signed-in layout). */
export type ReauthenticationAnswer = 'confirmed' | 'cancelled' | 'unavailable';

class Reauthentication {
  // Every request refused while the prompt is open waits for the one answer.
  private waiting: ((answer: ReauthenticationAnswer) => void)[] = [];
  private question = 0;
  private prompts = 0;
  private listeners = new Set<() => void>();

  /** Asks the person to confirm who they are, joining a question already open. */
  ask(): Promise<ReauthenticationAnswer> {
    if (this.prompts === 0) return Promise.resolve('unavailable');
    return new Promise((resolve) => {
      if (this.waiting.length === 0) this.question += 1;
      this.waiting.push(resolve);
      this.changed();
    });
  }

  /** Answers `question`, for every request waiting on it. Too late (it was answered, or another is open) does nothing. */
  answer(question: number, answer: 'confirmed' | 'cancelled') {
    if (question !== this.open()) return;
    const waiting = this.waiting;
    this.waiting = [];
    this.changed();
    waiting.forEach((resolve) => resolve(answer));
  }

  /** The number of the question on show, or 0 when there is none. */
  open = (): number => (this.waiting.length > 0 ? this.question : 0);

  /** The prompt is on the page and can ask. Returns the way to stop, which cancels a question still open. */
  promptOnShow(): () => void {
    this.prompts += 1;
    return () => {
      this.prompts -= 1;
      if (this.prompts === 0) this.answer(this.open(), 'cancelled');
    };
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  private changed() {
    this.listeners.forEach((listener) => listener());
  }
}

export const reauthentication = new Reauthentication();

/** The number of the question on show, or 0: the prompt's one input. */
export function useReauthenticationQuestion(): number {
  return useSyncExternalStore(reauthentication.subscribe, reauthentication.open);
}
