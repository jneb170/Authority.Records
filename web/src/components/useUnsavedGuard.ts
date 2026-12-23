// Unsaved changes, in one place. Every form with typed input reports it here, so the page knows whether it is editing
// (classic B0, D17: a tab that is editing shows a notice where an idle one would restart, and the agency selector is
// disabled while it edits, D16). Most forms also ask before the user leaves with typing unsaved (`useUnsavedGuard`, a
// navigation prompt and the browser's own on closing the tab); a few only report it (`useReportUnsaved`), which adds
// no prompt they did not have.
import { useBlocker } from '@tanstack/react-router';
import { useEffect, useState } from 'react';

// One entry per form holding unsaved input: an object of its own, so no two forms can share one.
const dirtyForms = new Set<object>();
const listeners = new Set<() => void>();
let leavingOnPurpose = false;

function notify() {
  for (const listener of [...listeners]) listener();
}

export const unsavedChanges = {
  /** True while a form on this page holds typed input that is not saved. */
  any(): boolean {
    return dirtyForms.size > 0;
  },

  /** Listens for a form starting or ending to hold unsaved input; returns the function that stops listening. */
  subscribe(listener: () => void): () => void {
    listeners.add(listener);
    return () => {
      listeners.delete(listener);
    };
  },

  /**
   * The user chose to leave the page and drop what is typed (the agency notice's "Discard and continue"): the load
   * that follows is not held up by the browser's "Leave site?" question a second time.
   */
  leaveWithoutAsking() {
    leavingOnPurpose = true;
  },

  /** The page is shown again after all (back-forward cache): the browser asks before closing it, as before. */
  resumeAsking() {
    leavingOnPurpose = false;
  },
};

/** Reports a form's unsaved input while `unsaved` is true, with no prompt on leaving. */
export function useReportUnsaved(unsaved: boolean) {
  const [form] = useState(() => ({}));
  useEffect(() => {
    if (!unsaved) return;
    dirtyForms.add(form);
    notify();
    return () => {
      dirtyForms.delete(form);
      notify();
    };
  }, [form, unsaved]);
}

export interface UnsavedGuardOptions {
  /**
   * Whether a navigation inside the app asks first; by default whenever `unsaved`. It is told where the navigation goes: a
   * change of the search parameters alone is a navigation too.
   */
  shouldBlock?: (move: { current: { pathname: string }; next: { pathname: string } }) => boolean;
  /** Whether closing or reloading the tab asks first; by default whenever `unsaved`. */
  beforeUnload?: () => boolean;
}

/**
 * Leaving with typed input unsaved asks first (frontend-conventions, "Unsaved changes"), and the input is reported
 * as unsaved (`unsavedChanges`). `unsaved` is the form's state as rendered; the options say when to ask if that
 * differs (a save that is navigating away, for example). The returned blocker is TanStack Router's, with its resolver.
 */
export function useUnsavedGuard(unsaved: boolean, options: UnsavedGuardOptions = {}) {
  useReportUnsaved(unsaved);
  const { shouldBlock = () => unsaved, beforeUnload = () => unsaved } = options;
  return useBlocker({
    shouldBlockFn: (move) => shouldBlock(move),
    enableBeforeUnload: () => !leavingOnPurpose && beforeUnload(),
    withResolver: true,
  });
}

/** For tests: forgets every report and the choice to leave. */
export function resetUnsavedChangesForTests() {
  dirtyForms.clear();
  leavingOnPurpose = false;
  notify();
}
