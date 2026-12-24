// The two kinds of rule the location validators have: a required text with a maximum length, and a maximum length.
import { z } from 'zod';

export const maxLength = (max: number) => z.string().max(max, `Must be ${max} characters or fewer.`);

/**
 * For a text that the server shows with `[Withheld]` where it names a protected person: the mark can be longer than the name, and the
 * text has to come back as it was shown. The server counts a save's length so too (`LocationFieldRules`).
 */
export const maxLengthShown = (max: number) =>
  z.string().refine((v) => v.replaceAll('[Withheld]', '').length <= max, `Must be ${max} characters or fewer.`);

/** NotEmpty() on the server: blank or only spaces is refused. */
export const requiredText = (message: string, max: number) =>
  maxLength(max).refine((v) => v.trim().length > 0, message);
