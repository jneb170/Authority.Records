import { useState } from 'react';
import { TextField } from '../../components/fields';

/**
 * The day in the address, typed or picked. What is typed stays the field's own until it is a day: a year half typed is one too
 * (0002), and written into the address and back it would empty the field under the typist.
 */
export function DayField({
  label,
  day,
  onDay,
  error,
}: {
  label: string;
  day: string | undefined;
  onDay: (day: string | undefined) => void;
  error?: string | undefined;
}) {
  const [shown, setShown] = useState(day);
  const [typed, setTyped] = useState(day ?? '');
  // Changed from elsewhere: a link, Back, "Show them all".
  if (shown !== day) {
    setShown(day);
    setTyped(day ?? '');
  }
  return (
    <TextField
      label={label}
      type="date"
      value={typed}
      error={error}
      onChange={(value) => {
        setTyped(value);
        if (value === '' || value >= '1900-01-01') onDay(value || undefined);
      }}
    />
  );
}
