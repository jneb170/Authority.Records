// Keeps a screen's report-wide hotkeys from firing inside a subform that is saved by itself (a person on the report, a
// NIBRS offense, victim or offender): Save there saves the subform, and Release, New and Modify stop there, so a key
// pressed while typing never saves the report or releases its lock (Escape is the default Release key).
import { useEffect, useRef, type RefObject } from 'react';
import type { AgencySettings } from '../api/agency';
import { leftToControl, matchesBinding } from './shortcuts';

type Hotkeys = AgencySettings['hotkeys'];

export function useContainHotkeys(
  ref: RefObject<HTMLElement | null>,
  hotkeys: Hotkeys | undefined,
  onSave: () => void,
) {
  const onSaveRef = useRef(onSave);
  useEffect(() => {
    onSaveRef.current = onSave;
  });
  useEffect(() => {
    const el = ref.current;
    if (!el || !hotkeys) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.defaultPrevented || leftToControl(event)) return;
      if (matchesBinding(event, hotkeys.save)) {
        event.preventDefault();
        event.stopPropagation();
        onSaveRef.current();
      } else if (
        matchesBinding(event, hotkeys.release) ||
        matchesBinding(event, hotkeys.new) ||
        matchesBinding(event, hotkeys.modify)
      ) {
        event.preventDefault();
        event.stopPropagation();
      }
    };
    el.addEventListener('keydown', onKey);
    return () => el.removeEventListener('keydown', onKey);
  }, [ref, hotkeys]);
}
