// The state every small evidence form keeps while it sends: the screen's own checks first, then the server's answer on the fields
// it is about, in the summary, or as it comes (formErrors.ts).
import { useState } from 'react';
import { placeServerErrors, without, type Errors } from './formErrors';

export function useFormSend(
  fieldFor: (serverKey: string) => string | undefined,
  codeFields: Record<string, string> = {},
) {
  const [errors, setErrors] = useState<Errors>({});
  const [other, setOther] = useState<string[]>([]);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [submitCount, setSubmitCount] = useState(0);
  return {
    errors,
    other,
    problem,
    busy,
    submitCount,
    /** Its value changed, so what was said of the field no longer stands. */
    clear: (name: string) => setErrors((prev) => without(prev, name)),
    dismiss: () => setProblem(undefined),
    /**
     * Sends unless the screen found something first; true when the server took it. `after` is what follows then (reading the records
     * again, closing the form): the form stays busy until it is over, so nothing is sent twice.
     */
    send: async (found: Errors, act: () => Promise<unknown>, after?: () => Promise<unknown>): Promise<boolean> => {
      setProblem(undefined);
      setOther([]);
      setErrors(found);
      setSubmitCount((n) => n + 1);
      if (Object.keys(found).length > 0) return false;
      setBusy(true);
      try {
        await act();
        await after?.();
        return true;
      } catch (e) {
        const placed = placeServerErrors(e, fieldFor, codeFields);
        if (placed) {
          setErrors(placed.errors);
          setOther(placed.other);
        } else setProblem(e);
        return false;
      } finally {
        setBusy(false);
      }
    },
  };
}
