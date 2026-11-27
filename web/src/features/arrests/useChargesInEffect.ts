// Whether the arrest's charges were in effect on the arrest date, as the server says (GET /charges/in-effect, #329):
// the catalogue's own rule, under which a row of the first state list the agency imported counts as in effect before
// that list's date, so a charge's raw dates are never compared on screen. No answer (no date yet, a request out or
// failed) means no warning, never a guess. As on the incident's offenses (#353): the date is asked once it settles
// (typing a year passes through 0002, 0020…), the charges go in requests of at most 100 (the route's limit), and while
// a new set of charges is asked about for the same date, the answers already in still show.
import { useQueries } from '@tanstack/react-query';
import { chargesInEffectQuery, inEffectById } from '../../api/lookups';
import { useDebounced } from '../../components/useDebounced';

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
 * The in-effect answers for these charges on this date (yyyy-mm-dd, as typed). Only for a user with charge.read, which
 * the route needs: the arrest's charge sections are shown to no one else.
 */
export function useChargesInEffect(onDate: string | undefined, chargeIds: readonly string[]): ChargesInEffect {
  const on = useDebounced(onDate || undefined, 400);
  const ids = [...new Set(chargeIds)].sort();
  const batches = Array.from({ length: Math.ceil(ids.length / batchSize) }, (_, i) =>
    ids.slice(i * batchSize, (i + 1) * batchSize),
  );
  const answers = useQueries({
    queries: batches.map((batch) => ({
      ...chargesInEffectQuery(on ?? '', batch),
      enabled: on !== undefined,
      placeholderData: (previous: Answer | undefined, query?: { queryKey: readonly unknown[] }) =>
        query?.queryKey[2] === on ? previous : undefined,
    })),
  });
  // Answers for the date on screen only: while the date is being changed, none.
  const current = on !== undefined && on === (onDate || undefined);
  const byId = inEffectById(current ? answers.flatMap((a) => a.data ?? []) : undefined);
  return {
    inEffect: (chargeId) => byId.get(chargeId),
    checkFailed: current && answers.some((a) => a.isError),
  };
}
