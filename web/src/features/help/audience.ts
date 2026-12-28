// Whose work a Help task is, and which tasks belong to the screen the person came from. Both follow the menu: a task
// names the menu entry it starts from, and the menu already knows who may see that entry (permissions, a module switched
// off, what the agency has switched on). Never a role's name: agencies make their own roles.
import { useState } from 'react';
import { useCurrentUser } from '../../auth/session';
import { currentEntryOf, type NavEntry } from '../../layout/navigation';
import { useMenuSections } from '../../layout/menuSections';
import { cameFrom, type Screen } from './cameFrom';
import type { GuideTask, HelpTask } from './guides';

export function isWorkOf(task: GuideTask, entries: readonly NavEntry[], permissions: readonly string[]): boolean {
  if (task.menu !== undefined && !entries.some((entry) => entry.label === task.menu)) return false;
  return task.needs === undefined || task.needs.some((permission) => permissions.includes(permission));
}

/** The menu entry the screen belongs to, if the menu shows this person one. */
export function entryOf(screen: Screen | undefined, entries: readonly NavEntry[]): NavEntry | undefined {
  if (!screen) return undefined;
  const to = currentEntryOf(entries, screen.pathname, screen.search);
  return to === undefined ? undefined : entries.find((entry) => entry.to === to);
}

export interface HelpAudience {
  /** Whether the task is this person's work. */
  isYours: (task: GuideTask) => boolean;
  /** The menu entry a task starts from, where the menu shows it to this person. */
  entryFor: (task: GuideTask) => NavEntry | undefined;
  /** The menu entry of the screen the person was on before Help, where it has tasks of theirs. */
  from: { entry: NavEntry; tasks: readonly HelpTask[] } | undefined;
}

export function useHelpAudience(tasks: readonly HelpTask[]): HelpAudience {
  const user = useCurrentUser();
  const entries = useMenuSections(user).flatMap((section) => section.entries);
  // Where the person was when they opened Help: read once, since Help's own pages are never noted.
  const [screen] = useState(cameFrom);
  const isYours = (task: GuideTask) => isWorkOf(task, entries, user.permissions);
  const entry = entryOf(screen, entries);
  const theirs = entry ? tasks.filter((task) => task.menu === entry.label && isYours(task)) : [];
  return {
    isYours,
    entryFor: (task) => entries.find((e) => e.label === task.menu),
    from: entry && theirs.length > 0 ? { entry, tasks: theirs } : undefined,
  };
}
