// A refusal of the server's on the fields of a window: what belongs to a field is shown there, the rest above the form.
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { serverFieldKey } from '../../components/form';

export type FieldErrors<F extends string> = Partial<Record<F, string>>;

/**
 * The refusal's messages by the window's own field, and whether every one of them has a field. `fields` names a window's field for
 * each of the server's (in lower case); `codes` for a refusal that is about one field and comes with a code.
 */
export function placeErrors<F extends string>(
  error: unknown,
  fields: Readonly<Record<string, F>>,
  codes: Readonly<Record<string, F>> = {},
): { errors: FieldErrors<F>; isPlaced: boolean } {
  const errors: FieldErrors<F> = {};
  if (!(error instanceof ApiProblem)) return { errors, isPlaced: false };
  const ofCode = codes[error.code ?? ''];
  if (ofCode && error.problem.detail) {
    errors[ofCode] = error.problem.detail;
    return { errors, isPlaced: true };
  }
  const said = Object.entries(error.problem.errors ?? {});
  if (error.code !== ProblemCodes.validation && said.length === 0) return { errors, isPlaced: false };
  let isPlaced = said.length > 0;
  for (const [name, messages] of said) {
    const field = fields[serverFieldKey(name)];
    if (field) errors[field] = [errors[field], ...messages].filter(Boolean).join(' ');
    else isPlaced = false;
  }
  return { errors, isPlaced };
}
