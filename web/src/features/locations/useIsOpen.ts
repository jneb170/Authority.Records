import { useEffect, useRef } from 'react';

/** Whether the window is still open when an answer comes: one that was cancelled must not close the window opened after it. */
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
