// The two kinds of rule the location validators have: a required text with a maximum length, and a maximum length.
import { z } from 'zod';

export const maxLength = (max: number) => z.string().max(max, `Must be ${max} characters or fewer.`);

/** NotEmpty() on the server: blank or only spaces is refused. */
export const requiredText = (message: string, max: number) =>
  maxLength(max).refine((v) => v.trim().length > 0, message);
