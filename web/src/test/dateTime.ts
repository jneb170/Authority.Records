// Entering and reading a DateTimeField in a test by its label, as "yyyy-mm-ddThh:mm" (the form's value): the date part
// takes the date as a browser's date control gives it, the time part is typed.
import { fireEvent, screen } from '@testing-library/react';

const escape = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** The date and time parts of the DateTimeField labelled `label`. */
export function dateTimeParts(label: string) {
  return {
    date: screen.getByLabelText(new RegExp(`^${escape(label)}, date`)) as HTMLInputElement,
    time: screen.getByRole('textbox', { name: new RegExp(`^${escape(label)}, time`) }) as HTMLInputElement,
  };
}

/** Sets the field labelled `label` to `value` ("2026-11-20T08:15", or "" to clear both parts). */
export function setDateTime(label: string, value: string) {
  const { date, time } = dateTimeParts(label);
  const [d = '', t = ''] = value ? value.split('T') : [];
  fireEvent.change(date, { target: { value: d } });
  fireEvent.change(time, { target: { value: t } });
  fireEvent.blur(time);
}

/** The field's two parts read as one value ("2026-11-20T08:15"; "" when both are empty). */
export function dateTimeValue(label: string): string {
  const { date, time } = dateTimeParts(label);
  return date.value || time.value ? `${date.value}T${time.value}` : '';
}
