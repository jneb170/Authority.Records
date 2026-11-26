// The value after the user has stopped changing it for `ms`. The incident screens have the same hook
// (features/incidents/useDebounced.ts); when it moves to web/src/components/ (the incident session's PR 3), this file
// goes and the arrests screens use that one.
import { useEffect, useState } from 'react';

export function useDebouncedValue<T>(value: T, ms = 300): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), ms);
    return () => window.clearTimeout(timer);
  }, [value, ms]);
  return settled;
}
