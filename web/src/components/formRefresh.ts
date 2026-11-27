// A record form kept up to date with the newest read while the user edits it, and the record version the edits began
// from (#278). Shared by every record screen that edits under a lock.
import { useEffect, useRef } from 'react';
import type { FieldValues, UseFormReset } from 'react-hook-form';

/**
 * Replaces every value the user has not edited with the newest read (after a save, on focus, after Modify), and keeps
 * the edits: a change another user saved while this user's lock had lapsed shows up, and is not sent back as the
 * screen first loaded it. Both options: with `keepDirtyValues` alone, react-hook-form 7.66 renders once with
 * `isDirty` false before it computes it again, and that render lets go of the edit's base version and the leave guard.
 */
export function useRefreshFromRead<T extends FieldValues>(reset: UseFormReset<T>, defaults: T) {
  useEffect(() => {
    reset(defaults, { keepDirtyValues: true, keepDirty: true });
  }, [defaults, reset]);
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
