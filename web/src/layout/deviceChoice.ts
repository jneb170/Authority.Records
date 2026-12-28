// What one person chose on this device about the app's own layout, as text under a key with their id: which groups of the menu
// are folded (menuFolds.ts), whether the Recent panel stands open (features/recent/RecentProvider.tsx),
// whether every part of a record's form opens with Modify (components/openAllChoice.ts). Never anything about a
// record. Every tab follows a change, and where storage is blocked (a private window) the choice lasts as long as the page.
import { useSyncExternalStore } from 'react';

export function deviceChoice(prefix: string) {
  const listeners = new Set<() => void>();
  const unstored = new Map<string, string>();

  const read = (userId: string): string => {
    try {
      return unstored.get(userId) ?? window.localStorage.getItem(prefix + userId) ?? '';
    } catch {
      return '';
    }
  };

  const write = (userId: string, text: string) => {
    try {
      window.localStorage.setItem(prefix + userId, text);
      unstored.delete(userId);
    } catch {
      unstored.set(userId, text);
    }
    listeners.forEach((l) => l());
  };

  const subscribe = (listener: () => void) => {
    listeners.add(listener);
    // Another tab's change.
    window.addEventListener('storage', listener);
    return () => {
      listeners.delete(listener);
      window.removeEventListener('storage', listener);
    };
  };

  /** What the person chose, kept current; an empty text until they choose. */
  const useChoice = (userId: string): string => useSyncExternalStore(subscribe, () => read(userId));

  return { read, write, useChoice };
}
