import { useEffect, useRef } from 'react';

/**
 * Whether this window, page or form is still open when an answer comes: a window that was cancelled must not close the one opened after it, and
 * who left a page during a long upload is not brought back.
 */
export function useIsOpen() {
  const isOpen = useRef(true);
  useEffect(() => {
    isOpen.current = true;
    return () => {
      isOpen.current = false;
    };
  }, []);
  return isOpen;
}
