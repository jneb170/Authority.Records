// Errors on an evidence form's fields: the screen's own checks first, then the server's, which decides. A validation error
// (400) names its properties (`Values.Quantity`, `LocationId`), which `fieldFor` maps to the form's fields; a rule's refusal
// (422) carries a code, some of which belong to one field (`evidence.witness.required` on the witness). What has no field is
// listed in the summary; any other error is shown as it comes (ProblemMessage).
import type { FieldErrors } from 'react-hook-form';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { serverFieldKey } from '../../components/form';

export type Errors = Record<string, string>;

/** The shape the shared error summary reads. */
export const asFieldErrors = (errors: Errors) =>
  Object.fromEntries(
    Object.entries(errors).map(([name, message]) => [name, { type: 'server', message }]),
  ) as FieldErrors<Record<string, string>>;

export interface PlacedErrors {
  errors: Errors;
  other: string[];
}

/**
 * The server's errors placed on the form's fields, or undefined when the error is not one the form places (a 403, a 409, a
 * refused batch): the screen shows those as they come.
 */
export function placeServerErrors(
  error: unknown,
  fieldFor: (serverKey: string) => string | undefined,
  codeFields: Record<string, string> = {},
): PlacedErrors | undefined {
  if (!(error instanceof ApiProblem)) return undefined;
  if (error.code === ProblemCodes.validation) {
    const errors: Errors = {};
    const other: string[] = [];
    for (const [name, messages] of Object.entries(error.problem.errors ?? {})) {
      const field = fieldFor(serverFieldKey(name));
      const message = messages.join(' ');
      if (field && !errors[field]) errors[field] = message;
      else other.push(message);
    }
    if (Object.keys(errors).length === 0 && other.length === 0 && error.problem.detail)
      other.push(error.problem.detail);
    return { errors, other };
  }
  const field = error.code ? codeFields[error.code] : undefined;
  if (field && error.problem.detail) return { errors: { [field]: error.problem.detail }, other: [] };
  return undefined;
}

/** A refusal's words, when it is one. */
export const problemDetail = (error: unknown): string | undefined =>
  error instanceof ApiProblem ? (error.problem.detail ?? undefined) : undefined;

/** The errors without one field's (it was changed, so its error no longer stands). */
export function without(errors: Errors, name: string): Errors {
  if (!(name in errors)) return errors;
  return Object.fromEntries(Object.entries(errors).filter(([key]) => key !== name));
}
