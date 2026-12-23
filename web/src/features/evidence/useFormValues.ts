// The values of a small evidence form, by field: what is typed or chosen, as text. A change takes back what was said of the field.
import { useState } from 'react';

export function useFormValues(start: Record<string, string>, clear: (name: string) => void) {
  const [first] = useState(start);
  const [values, setValues] = useState(start);
  return {
    values,
    v: (name: string) => values[name] ?? '',
    /** The value as it is sent: trimmed, and null when blank. */
    text: (name: string) => (values[name] ?? '').trim() || null,
    changed: Object.keys(values).some((k) => values[k] !== (first[k] ?? '')),
    set: (name: string) => (value: string) => {
      setValues((prev) => ({ ...prev, [name]: value }));
      clear(name);
    },
  };
}

export type FormValues = ReturnType<typeof useFormValues>;
