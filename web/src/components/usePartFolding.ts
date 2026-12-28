// What stays on a record's screen though it is empty (roadmap 4.13, D3): a part somebody opened, or that had something in
// it, does not fold away again during the visit, so nothing on the page goes from under the reader. Which parts are empty
// is the record's to say (the incident's incidentParts.ts); this only remembers.
import { useCallback, useEffect, useState } from 'react';

export interface PartFolding<K extends string> {
  kept: ReadonlySet<K>;
  /** The part to show with its Add form open, from its button on the card. */
  adding: K | undefined;
  /** Keeps a part on the page for the visit. */
  keep: (key: K) => void;
  /** Opens a folded part; with `adding`, at its Add form. */
  open: (key: K, options?: { adding: boolean }) => void;
}

export function usePartFolding<K extends string>(
  parts: readonly { key: K; headingId: string }[],
  /** Whether the part holds something now. */
  isFilled: (key: K) => boolean,
): PartFolding<K> {
  // A link to a part (`#sec-vehicles`) finds it open.
  const [kept, setKept] = useState<ReadonlySet<K>>(() => new Set(linkedPart(parts)));
  const [adding, setAdding] = useState<K>();
  const seen = parts.filter((p) => isFilled(p.key) && !kept.has(p.key));
  if (seen.length > 0) setKept(new Set([...kept, ...seen.map((p) => p.key)]));

  const keep = useCallback((key: K) => setKept((now) => (now.has(key) ? now : new Set([...now, key]))), []);
  const open = useCallback(
    (key: K, options?: { adding: boolean }) => {
      keep(key);
      setAdding(options?.adding ? key : undefined);
    },
    [keep],
  );
  useEffect(() => {
    const onHashChange = () => linkedPart(parts).forEach(keep);
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, [parts, keep]);
  return { kept, adding, keep, open };
}

const linkedPart = <K extends string>(parts: readonly { key: K; headingId: string }[]): K[] =>
  parts.filter((p) => window.location.hash === `#${p.headingId}`).map((p) => p.key);
