// The errors on an arrest's charge lines, for the lines and the form's error summary: what the screen finds once a save
// was tried, kept up to date as the lines are corrected, and what the server refused, until that line is changed.
import { useCallback, useState } from 'react';
import { lineErrors, lineFieldName, placeOf, takeLineErrors, type ChargeLine, type LineError } from './chargeLines';

const fieldLabels = { counts: 'counts', offenseDate: 'offense date', charge: 'charge' } as const;

export function useChargeLineErrors(lines: ChargeLine[], arrestedOn: string | undefined) {
  const [checking, setChecking] = useState(false);
  const [refused, setRefused] = useState<(LineError & { line: ChargeLine | undefined })[]>([]);
  const found = checking ? lineErrors(lines, arrestedOn) : [];
  const errors: LineError[] = [
    ...found,
    // A line is replaced when it is changed, so the refusal goes once its line is another object.
    ...refused.filter(
      (r) => lines.some((l) => l === r.line) && !found.some((f) => f.key === r.key && f.field === r.field),
    ),
  ];
  /** Puts a refused save's errors on the lines it sent, and answers the refusal without them. */
  const refuse = useCallback((problem: unknown, sent: ChargeLine[]) => {
    const { errors: placed, rest } = takeLineErrors(problem, sent);
    setRefused(placed.map((e) => ({ ...e, line: sent.find((l) => l.key === e.key) })));
    return { rest };
  }, []);
  const label = (e: LineError) => {
    const line = lines.find((l) => l.key === e.key);
    return `Charge ${placeOf(lines, e.key) ?? ''}, ${line?.charge.offenseName ?? ''}, ${fieldLabels[e.field]}`;
  };
  return {
    errors,
    /** For the form's ErrorSummary, beside its own errors and labels. */
    summary: {
      errors: Object.fromEntries(
        errors.map((e) => [lineFieldName(e.key, e.field), { type: 'line', message: e.message }]),
      ),
      labels: Object.fromEntries(errors.map((e) => [lineFieldName(e.key, e.field), label(e)])),
    },
    /** Checks the lines as a save is tried; false when one needs attention. */
    check: () => {
      setChecking(true);
      return lineErrors(lines, arrestedOn).length === 0;
    },
    refuse,
    clear: () => {
      setChecking(false);
      setRefused([]);
    },
  };
}
