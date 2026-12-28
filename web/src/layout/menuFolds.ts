// Which groups of the menu each person keeps open and which folded, remembered on this device. Only what they folded or
// opened themselves is kept, by the group's title: any other group is as `menuGroups` starts it. The pages the host still
// serves read and write the same value (Modules.Records.UI/wwwroot/js/menu.js), so a group is the same on both.
import { useSyncExternalStore } from 'react';
import type { NavGroup } from './navigation';

/** The host's menu.js uses the same key. */
const keyOf = (userId: string) => `ar.menu.${userId}`;

const listeners = new Set<() => void>();
/** Where storage is blocked (a private window), the choice lasts as long as the page. */
const unstored = new Map<string, string>();

function stored(userId: string): string {
  try {
    return unstored.get(userId) ?? window.localStorage.getItem(keyOf(userId)) ?? '';
  } catch {
    return '';
  }
}

function choicesIn(text: string): Readonly<Record<string, unknown>> {
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : {};
  } catch {
    return {};
  }
}

function setOpen(userId: string, title: string, open: boolean) {
  const text = JSON.stringify({ ...choicesIn(stored(userId)), [title]: open });
  try {
    window.localStorage.setItem(keyOf(userId), text);
    unstored.delete(userId);
  } catch {
    unstored.set(userId, text);
  }
  listeners.forEach((l) => l());
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  // Another tab's change.
  window.addEventListener('storage', listener);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', listener);
  };
}

export function useMenuFolds(userId: string) {
  const choices = choicesIn(useSyncExternalStore(subscribe, () => stored(userId)));
  return {
    isOpen: (group: NavGroup): boolean => {
      const choice = Object.hasOwn(choices, group.title) ? choices[group.title] : undefined;
      return typeof choice === 'boolean' ? choice : group.openAtFirst;
    },
    setOpen: (group: NavGroup, open: boolean) => setOpen(userId, group.title, open),
  };
}
