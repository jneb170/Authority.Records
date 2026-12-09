// After a refused save, the focus goes to the first field marked invalid, so a keyboard or screen-reader user hears the
// error at once instead of staying on Save (the accessibility rules of the frontend conventions). The fields are marked
// on the next render, so the focus moves once it has happened.
import { useEffect, useState, type RefObject } from 'react';

const invalid = '[data-invalid] input, [data-invalid] button, [aria-invalid="true"]';

/** Returns the call that, after the render the errors cause, focuses the first invalid field in the form. */
export function useFocusFirstInvalid(form: RefObject<HTMLElement | null>): () => void {
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    if (attempt) form.current?.querySelector<HTMLElement>(invalid)?.focus();
  }, [attempt, form]);
  return () => setAttempt((n) => n + 1);
}
