// The four hotkeys in use for the user (New, Modify, Save, Release; HotkeyBindings.cs), as the Blazor
// KeyboardShortcutHandler handles them. A screen registers the actions it offers; the bindings come from
// /agency/settings. A key is ignored while a dialog, menu or listbox has focus, so Escape closes that first; Escape is
// also left to a combobox (a search picker), so it never releases the record's lock there: Release is Escape by
// default. Other keys still work in a combobox, so Save saves from inside a picker.
import { useEffect, useRef } from 'react';
import { useAgencySettings } from '../api/agency';

export type ShortcutAction = 'new' | 'modify' | 'save' | 'release';

/** Does the keyboard event match a binding such as "Alt+N", "F2" or "Escape"? */
export function matchesBinding(
  event: Pick<KeyboardEvent, 'key' | 'altKey' | 'ctrlKey' | 'shiftKey' | 'metaKey'>,
  binding: string,
): boolean {
  const parts = binding.split('+').map((p) => p.trim().toLowerCase());
  const key = parts.pop();
  if (!key) return false;
  const want = { alt: parts.includes('alt'), ctrl: parts.includes('ctrl'), shift: parts.includes('shift') };
  if (event.altKey !== want.alt || event.ctrlKey !== want.ctrl || event.shiftKey !== want.shift || event.metaKey)
    return false;
  const pressed = event.key.toLowerCase();
  return pressed === key || (key === 'esc' && pressed === 'escape');
}

// An alert dialog too: a confirmation, or the agency notice (classic B0, D17), which no hotkey may act behind.
function insideOverlay(target: EventTarget | null): boolean {
  return (
    target instanceof Element &&
    Boolean(target.closest('[role="dialog"], [role="alertdialog"], [role="listbox"], [role="menu"]'))
  );
}

/** Is the key one the focused control keeps for itself? */
export function leftToControl(event: Pick<KeyboardEvent, 'key' | 'target'>): boolean {
  if (insideOverlay(event.target)) return true;
  return (
    event.key === 'Escape' && event.target instanceof Element && Boolean(event.target.closest('[role="combobox"]'))
  );
}

/** Registers the screen's shortcut actions while it is mounted. Returns the bindings, for showing them. */
export function useShortcuts(actions: Partial<Record<ShortcutAction, () => void>>) {
  const { data } = useAgencySettings();
  const bindings = data?.hotkeys;
  const actionsRef = useRef(actions);
  useEffect(() => {
    actionsRef.current = actions;
  });

  useEffect(() => {
    if (!bindings) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.defaultPrevented || leftToControl(event)) return;
      for (const action of ['new', 'modify', 'save', 'release'] as const) {
        const run = actionsRef.current[action];
        if (run && matchesBinding(event, bindings[action])) {
          event.preventDefault();
          run();
          return;
        }
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [bindings]);

  return bindings;
}

/** "Alt+N" as shown in a <kbd>: "Alt N". */
export const showBinding = (binding: string | undefined) => binding?.replace(/\+/g, ' ');
