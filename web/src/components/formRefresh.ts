// A record form kept up to date with the newest read while the user edits it, and the record version the edits began
// from (#278). Shared by every record screen that edits under a lock.
import { useEffect, useRef } from 'react';
import type { FieldValues, UseFormGetValues, UseFormReset } from 'react-hook-form';

/** Two plain form values (strings, numbers, booleans, null, arrays and objects of them) hold the same data. */
function sameValues(a: unknown, b: unknown): boolean {
  if (Object.is(a, b)) return true;
  if (typeof a !== 'object' || typeof b !== 'object' || a === null || b === null) return false;
  if (Array.isArray(a) !== Array.isArray(b)) return false;
  const keys = new Set([...Object.keys(a), ...Object.keys(b)]);
  for (const key of keys) {
    if (!sameValues((a as Record<string, unknown>)[key], (b as Record<string, unknown>)[key])) return false;
  }
  return true;
}

/**
 * Replaces every value the user has not edited with the newest read (after a save, on focus, after Modify), and keeps
 * the edits: a change another user saved while this user's lock had lapsed shows up, and is not sent back as the
 * screen first loaded it. Both options: with `keepDirtyValues` alone, react-hook-form 7.66 renders once with
 * `isDirty` false before it computes it again, and that render lets go of the edit's base version and the leave guard.
 * `keepDirty` keeps the dirty state as it was, so a read that now holds exactly what is on screen (the save's answer
 * was lost, or the same edit was saved in another tab) resets fully: nothing is left unsaved, and the base version
 * follows that read. The errors the user is fixing (a refused save's field errors and summary) stay through a refresh.
 *
 * `paused` while the screen's own save is in flight: a save puts its answer in the cache before it has finished, and a
 * refresh then would end the form's submitting state (`reset` always does), letting Save be pressed again with the
 * version the save began from, refused as a change made meanwhile. The save resets the form itself when it is done. A
 * read that arrived while paused is applied once `paused` is lifted; if none did, nothing runs, and a refused save keeps
 * its submitted state (the resolver goes on re-validating as the user fixes what the server refused). A refresh keeps
 * the submitted state and count either way.
 */
export function useRefreshFromRead<T extends FieldValues>(
  form: { reset: UseFormReset<T>; getValues: UseFormGetValues<T> },
  defaults: T,
  { paused = false }: { paused?: boolean } = {},
) {
  const { reset, getValues } = form;
  // The read last applied: lifting the pause applies only a read that came meanwhile.
  const applied = useRef<T | undefined>(undefined);
  useEffect(() => {
    if (paused || applied.current === defaults) return;
    applied.current = defaults;
    const kept = { keepIsSubmitted: true, keepSubmitCount: true } as const;
    reset(defaults, { ...kept, keepDirtyValues: true, keepDirty: true, keepErrors: true });
    // Nothing left unsaved: the dirty state and the errors go with the edits they were about. keepFieldsRef keeps the
    // fields registered: a reset without it empties react-hook-form's field registry until the next render, and a
    // keystroke meanwhile (the lock's read landing as the user starts typing) is dropped and the old text comes back.
    if (sameValues(getValues(), defaults)) reset(defaults, { ...kept, keepFieldsRef: true });
  }, [defaults, reset, getValues, paused]);
}

/**
 * The version the edits on screen began from: the record as shown when the first change was made. While nothing is
 * changed (`pending` false) it follows each read; from the first change it stays, so a save over a version someone
 * else saved meanwhile is refused with `concurrency` rather than undoing their work.
 */
export function useEditBaseVersion(version: string | undefined, pending: boolean) {
  const base = useRef(version);
  useEffect(() => {
    if (!pending) base.current = version;
  });
  return base;
}
