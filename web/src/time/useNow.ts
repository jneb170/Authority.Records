// The time as it passes while a page stays open, for a deadline that came with a read: the page counts on with the
// browser's own clock instead of asking the server again.
import { useEffect, useState } from 'react';

/**
 * Now, to about 20 seconds, while `runs`. Nothing ticks otherwise, so a deadline that a save starts counts from its read
 * (`readAt`, by the browser's clock), not from when the page opened.
 */
export function useNow(readAt: number, runs: boolean): number {
  const [ticked, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!runs) return;
    const timer = window.setInterval(() => setNow(Date.now()), 20_000);
    return () => window.clearInterval(timer);
  }, [runs]);
  return Math.max(ticked, readAt);
}
