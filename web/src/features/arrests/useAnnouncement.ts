// A polite live region's text. A message equal to the one before it would not change the region, so it would not be
// read again ("X is already linked." twice): each message alternates a trailing no-break space, which changes the
// text without changing what is read.
import { useState } from 'react';

const noBreakSpace = String.fromCharCode(0xa0);

export function useAnnouncement(): [string, (message: string) => void] {
  const [state, setState] = useState({ text: '', count: 0 });
  const say = (message: string) => setState((s) => ({ text: message, count: s.count + 1 }));
  return [state.count % 2 === 0 ? state.text : state.text + noBreakSpace, say];
}
