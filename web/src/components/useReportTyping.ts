// Text in a search box of which nothing is chosen yet, told to the form the box stands in: a part of a record's form that
// closes takes its fields off the page, and the text with them (components/FormPart.tsx).
import { useEffect, useEffectEvent } from 'react';

/** Tells `onTyping` whether `text` holds anything, each time that changes, and that it does not once the box is gone. */
export function useReportTyping(text: string, onTyping: ((typing: boolean) => void) | undefined) {
  const typing = text.trim() !== '';
  const report = useEffectEvent((value: boolean) => onTyping?.(value));
  useEffect(() => {
    if (!typing) return;
    report(true);
    return () => report(false);
  }, [typing]);
}
