// Whether the screen is still the one shown, asked when an answer comes: one that then leads to another page (a proposal, a release
// that left nothing to keep the contact) must not take a user who has gone elsewhere meanwhile.
import { useCallback, useEffect, useRef } from 'react';

export function useIsHere(): () => boolean {
  const shown = useRef(false);
  useEffect(() => {
    shown.current = true;
    return () => {
      shown.current = false;
    };
  }, []);
  return useCallback(() => shown.current, []);
}
