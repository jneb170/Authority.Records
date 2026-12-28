// Which parts of a record's form are open while the record is edited (roadmap 4.13, D6). The record keeps the place and
// the look it is read in; Modify takes its lock, and each part of its one form opens to its fields by itself. This only
// remembers what is open: the values stay in the screen's form whether their part is open or not.
import { useState } from 'react';

/** What the screen knows of a part, as things stand. */
export interface PartFacts {
  /** Something in it differs from the record: it stays open, and offers no Close. */
  unsaved: boolean;
  /** One of its fields has an error: it stays open too. */
  hasError: boolean;
  /** It opens by itself, once in each edit: the agency requires it and it is missing, or a new draft lacks it. */
  asks: boolean;
}

/** A part as `FormPart` draws it. */
export interface OpenPart {
  /** Its fields are on the page, in place of its text. */
  shown: boolean;
  unsaved: boolean;
  /** The record is being edited: the part offers its button. */
  editing: boolean;
  canClose: boolean;
  open: () => void;
  close: () => void;
}

export interface FormParts<K extends string> {
  of: (key: K) => OpenPart;
  open: (key: K) => void;
}

const nothing: ReadonlySet<never> = new Set();

export function useFormParts<K extends string>(
  facts: Record<K, PartFacts>,
  editing: boolean,
  /** "Open all": every part opens as the edit starts or as it is chosen, but those this user may not change. */
  all: { on: boolean; except?: readonly K[] } = { on: false },
): FormParts<K> {
  const keys = Object.keys(facts) as K[];
  const isHeld = (key: K) => facts[key].unsaved || facts[key].hasError;
  // A part stays open once it was shown, whatever opened it: the last error corrected, or a value put back as it was,
  // must not take the field from under whoever is typing in it.
  const [opened, setOpened] = useState<ReadonlySet<K>>(nothing);
  /** The parts that have opened by themselves in this edit: closed again, they stay closed. */
  const [offered, setOffered] = useState<ReadonlySet<K>>(nothing);
  /** "Open all" has opened the parts in this edit: one closed since stays closed. */
  const [spread, setSpread] = useState(false);
  const spreads = editing && all.on;
  if (spreads !== spread) {
    setSpread(spreads);
    if (spreads) setOpened((now) => new Set([...now, ...keys.filter((key) => !all.except?.includes(key))]));
    // Going back: what holds something not saved stays, by the lines below.
    else if (editing) setOpened(nothing);
  }
  if (editing) {
    const asking = keys.filter((key) => facts[key].asks && !offered.has(key));
    const opening = keys.filter((key) => !opened.has(key) && (isHeld(key) || asking.includes(key)));
    if (asking.length > 0) setOffered(new Set([...offered, ...asking]));
    if (opening.length > 0) setOpened((now) => new Set([...now, ...opening]));
  } else if (opened.size + offered.size > 0 && !keys.some(isHeld)) {
    // The edit is over with nothing kept from it: the next one starts closed. With values kept (a lapsed lock), the parts
    // that were open are open again when the lock is taken again.
    setOpened(nothing);
    setOffered(nothing);
  }

  const open = (key: K) => setOpened((now) => (now.has(key) ? now : new Set([...now, key])));
  const close = (key: K) => setOpened((now) => new Set([...now].filter((k) => k !== key)));
  return {
    open,
    of: (key) => ({
      shown: isHeld(key) || (editing && opened.has(key)),
      unsaved: facts[key].unsaved,
      editing,
      canClose: !isHeld(key),
      open: () => open(key),
      close: () => close(key),
    }),
  };
}
