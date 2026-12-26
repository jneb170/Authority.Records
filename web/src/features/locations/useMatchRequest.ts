// When the location form asks the index for the place being entered (LocationMatches.tsx): as the user leaves a field, and after a fill
// from the map, once what is typed names a place and is not what the record already says.
import { useCallback, useEffect, useRef, useState } from 'react';
import type { FindLocationMatchesRequest } from './api';
import { matchRequest, type LocationFormValues } from './locationForm';

export function useMatchRequest(getValues: () => LocationFormValues, loaded: LocationFormValues, excludeId?: string) {
  const [request, setRequest] = useState<FindLocationMatchesRequest>();
  const look = useCallback(() => {
    const next = matchRequest(getValues(), excludeId);
    const isAsLoaded = asksTheSame(next, matchRequest(loaded, excludeId));
    const wanted = isAsLoaded ? undefined : next;
    setRequest(wanted);
    return wanted;
  }, [getValues, loaded, excludeId]);

  // A listener on the fields' container, which takes no input of its own.
  const fields = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const container = fields.current;
    // The answer is drawn above the form's buttons and moves them. When it is a press on one of them that takes the focus, the question
    // waits until the press is over: a button that moved from under the pointer would miss it.
    let isPressing = false;
    let isWaiting = false;
    let timer: number | undefined;
    const press = () => (isPressing = true);
    const letGo = () => {
      isPressing = false;
      if (!isWaiting) return;
      isWaiting = false;
      timer = window.setTimeout(look);
    };
    const leave = () => {
      if (isPressing) isWaiting = true;
      else look();
    };
    container?.addEventListener('focusout', leave);
    window.addEventListener('pointerdown', press, true);
    window.addEventListener('pointerup', letGo, true);
    window.addEventListener('pointercancel', letGo, true);
    return () => {
      window.clearTimeout(timer);
      container?.removeEventListener('focusout', leave);
      window.removeEventListener('pointerdown', press, true);
      window.removeEventListener('pointerup', letGo, true);
      window.removeEventListener('pointercancel', letGo, true);
    };
  }, [look]);

  return { request, fields, look, clear: () => setRequest(undefined) };
}

/** Whether two requests ask for the same place: a review of matches is over once another place is typed. */
export const asksTheSame = (a: FindLocationMatchesRequest | undefined, b: FindLocationMatchesRequest | undefined) =>
  JSON.stringify(a) === JSON.stringify(b);
