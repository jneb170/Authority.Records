// Whether a record's charges were in effect on a date, as the server says (GET /charges/in-effect, #329): the
// catalogue's own rule, under which a row of the first state list the agency imported counts as in effect before that
// list's date, so a charge's raw dates are never compared on screen. Shared by the incident's offenses and the arrest's
// charges. No answer (no date yet, a request out or failed) means no warning, never a guess. The date is asked once it
// settles (typing a year passes through 0002, 0020…), the charges go in requests of at most 100 (the route's limit),
// and while a new set of charges is asked about for the same date, the answers already in still show.
import { useQueries, useQueryClient } from '@tanstack/react-query';
import { useDebounced } from '../components/useDebounced';
import { chargesInEffectQuery, inEffectById } from './lookups';

/** The route's limit on ids per request. */
const batchSize = 100;

type Answer = { chargeId: string; inEffect: boolean }[];

export interface ChargesInEffect {
  /** False only when the server said the charge was not in effect on the date on screen; undefined when unknown. */
  inEffect: (chargeId: string) => boolean | undefined;
  /** A request for the date on screen failed, so some charges went unchecked. */
  checkFailed: boolean;
}

/**
 * The in-effect answers for these charges on this date (yyyy-mm-dd). `enabled` is false for a user without
 * charge.read, which the route needs: then nothing is asked and nothing is said.
 */
export function useChargesInEffect(
  onDate: string | undefined,
  chargeIds: readonly string[],
  enabled = true,
): ChargesInEffect {
  const on = useDebounced(enabled ? onDate || undefined : undefined, 400);
  const ids = [...new Set(chargeIds)].sort();
  const batches = Array.from({ length: Math.ceil(ids.length / batchSize) }, (_, i) =>
    ids.slice(i * batchSize, (i + 1) * batchSize),
  );
  const queryClient = useQueryClient();
  const answers = useQueries({
    queries: batches.map((batch) => ({ ...chargesInEffectQuery(on ?? '', batch), enabled: on !== undefined })),
  });
  // Answers for the date on screen only: while the date is being changed, none.
  const current = enabled && on !== undefined && on === (onDate || undefined);
  // The answers already in for this date (an earlier set of charges, before one was added) show while the new set is
  // asked about; the newest answers win. (A placeholder would not carry over: useQueries matches observers by key.)
  const earlier = current
    ? queryClient.getQueriesData<Answer>({ queryKey: ['charges', 'in-effect', on] }).flatMap(([, data]) => data ?? [])
    : [];
  const byId = inEffectById(current ? [...earlier, ...answers.flatMap((a) => a.data ?? [])] : undefined);
  return {
    inEffect: (chargeId) => byId.get(chargeId),
    checkFailed: current && answers.some((a) => a.isError),
  };
}
