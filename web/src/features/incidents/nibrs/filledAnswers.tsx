// The answers for the state report that the entry page filled in and nobody has chosen since (roadmap 4.13, entry by type, E13
// and E14), as the report's screen shows them: a mark beside each one, the note above them until somebody has checked them,
// their list where the report is submitted or opened (which is the check: no tick box), and who checked them. Every row the
// server lists is one, whether or not it still holds the value filled in: nothing here compares.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { FieldLink } from '../../../components/ReadinessChecklist';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { incidentNibrsQuery, nibrsCodeListsQuery, type IncidentNibrs, type NibrsCodeLists } from './api';
import { meaningOf, offenseLabel } from './forms';
import styles from './nibrs.module.css';

export type FilledAnswers = NonNullable<IncidentNibrs['filledAnswers']>;

/** The mark of one answer of the view, or nothing for an answer the officer chose. */
export type MarkOf = (answer: string, entryId: string | null) => ReactNode;

/** Whether the report is a draft with filled-in answers nobody has checked: the part stays open and says so (E14). */
export const isToCheck = (nibrs: Pick<IncidentNibrs, 'filledAnswers'>, isDraft: boolean) =>
  isDraft && Boolean(nibrs.filledAnswers) && !nibrs.filledAnswers?.checkedOnUtc;

export function marksOf(filled: FilledAnswers | null | undefined, toCheck: boolean): MarkOf {
  return (answer, entryId) => {
    const row = filled?.answers.find((a) => a.answer === answer && (a.entryId ?? null) === entryId);
    if (!row) return null;
    const words = row.kind === 'Usual' ? 'usual answer' : 'filled in';
    // A space of its own, so a value and its mark are two words to a screen reader and in copied text.
    return (
      <>
        {' '}
        <span className={styles.filled}>{toCheck ? `${words}, check it` : words}</span>
      </>
    );
  };
}

/** "Filled in from the type, checked by Ana Rivera, Dec 29, 2026, 14:05 CST.": only whoever started the report is said to have checked it. */
export function checkedLine(filled: FilledAnswers, zone: string, clock: string): string | undefined {
  if (!filled.checkedOnUtc) return undefined;
  const did = { Checked: 'checked by', Submitted: 'submitted by', Opened: 'opened by' }[filled.checkedAs ?? ''];
  return `Filled in from the type, ${did ?? 'submitted by'} ${filled.checkedBy ?? 'Unknown user'}, ${formatInstant(utcInstant(filled.checkedOnUtc), zone, clock)}.`;
}

/** The filled-in answers in plain words, each once, in the order the part shows them. */
export function filledWords(nibrs: IncidentNibrs, lists: NibrsCodeLists): string[] {
  const listed = nibrs.filledAnswers?.answers ?? [];
  const has = (answer: string, entryId: string | null) =>
    listed.some((a) => a.answer === answer && (a.entryId ?? null) === entryId);
  const lower = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);
  const words = [
    ...nibrs.offenses.flatMap((o) => [has('offense', o.id) && `offense ${offenseLabel(lists, o.offenseCode)}`]),
    ...nibrs.offenses.flatMap((o) => [
      has('7', o.id) && lower(meaningOf(lists.attemptedCompleted, o.details.attemptedCompleted)),
      has('14', o.id) && 'no property taken',
      has('9', o.id) && `place ${meaningOf(lists.locationType, o.details.locationType)}`,
      has('8', o.id) && 'no sign of alcohol, drugs or a computer used',
      has('13', o.id) &&
        (o.details.weapons ?? [])
          .map(({ code }) => (code === '99' ? 'no weapon or force' : lower(meaningOf(lists.weaponForce, code))))
          .join(' and '),
      has('11', o.id) && `method of entry: ${lower(meaningOf(lists.methodOfEntry, o.details.methodOfEntry))}`,
    ]),
    ...nibrs.victims.flatMap((v) => {
      // Each half only while it is listed itself: the other is then the officer's own answer.
      const said = [
        has('25', v.id) && lower(meaningOf(lists.victimType, v.details.victimType)),
        has('24', v.id) && (v.details.offenseCodes ?? []).join(' and '),
        has('33', v.id) &&
          (v.details.injuries ?? [])
            .map((code) => (code === 'N' ? 'no injury' : lower(meaningOf(lists.injury, code))))
            .join(' and '),
        has('35', v.id) &&
          (v.details.relationships ?? [])
            .map((r) => {
              // "Victim Was Spouse": the victim is named already.
              const what = meaningOf(lists.relationship, r.code).replace(/^Victim Was /, '');
              return `${lower(what)} to offender ${r.offenderSequenceNumber}`;
            })
            .join(' and '),
      ].filter(Boolean);
      return said.length > 0 && `victim ${v.sequenceLabel}: ${said.join(', ')}`;
    }),
    ...nibrs.offenders.flatMap((o) => [has('36', o.id) && 'offender unknown (00)']),
    has('2A', null) && 'not a cargo theft',
  ].filter((said): said is string => Boolean(said));
  return [...new Set(words)];
}

/**
 * Holds the request that is the check (E14) unless whoever sends it saw what it records as checked. `said` is taken at the
 * press and `heldBecause` asked just before the request: a save's follow can change an answer between the two.
 */
export function useFilledAnswersCheck(incidentId: string) {
  const queryClient = useQueryClient();
  /** What the list beside the button says now, from the same reads: undefined until they have answered, when no list is drawn. */
  const said = (): string | undefined => {
    const nibrs = queryClient.getQueryData<IncidentNibrs>(incidentNibrsQuery(incidentId).queryKey);
    if (!nibrs) return undefined;
    if (!nibrs.filledAnswers) return '';
    const lists = queryClient.getQueryData<NibrsCodeLists>(nibrsCodeListsQuery().queryKey);
    return lists && filledWords(nibrs, lists).join('; ');
  };
  /**
   * Why the request is not sent, or undefined where the list still says what it said at the press. The answers are read again
   * each time, whatever the page holds of them: a read that failed, one still on its way, or a change made elsewhere leaves
   * the list as it was, and the server would record the check of answers nobody was shown. Throws where they cannot be read.
   * @param notDone "Not submitted". @param again "submit".
   */
  const heldBecause = async (atPress: string | undefined, notDone: string, again: string) => {
    const nibrs = await queryClient.fetchQuery({ ...incidentNibrsQuery(incidentId), staleTime: 0 });
    if (nibrs.filledAnswers) await queryClient.ensureQueryData(nibrsCodeListsQuery());
    if ((said() ?? '') === (atPress ?? '')) return undefined;
    return atPress === undefined
      ? `${notDone}: the answers filled in for the state report were not on the page yet. Check them, then ${again} the report.`
      : `${notDone}: an answer filled in for the state report has changed since it was listed here. Check it, then ${again} the report.`;
  };
  return { said, heldBecause };
}

/**
 * Beside the button that is the check (E14): what was filled in and nobody has changed. Nothing where there is none, or
 * until the reads have answered.
 */
export function FilledAnswersToCheck({
  incidentId,
  doing,
  inDialog = false,
}: {
  incidentId: string;
  doing: 'Submitting' | 'Opening';
  /** In the question before opening: a link would lead behind it. */
  inDialog?: boolean;
}) {
  // The NIBRS part's own read, from the cache: the part is on the page and keeps it fresh.
  const { data: nibrs } = useQuery({ ...incidentNibrsQuery(incidentId), enabled: false });
  const { data: lists } = useQuery({ ...nibrsCodeListsQuery(), enabled: Boolean(nibrs?.filledAnswers) });
  if (!nibrs?.filledAnswers || !lists) return null;
  const words = filledWords(nibrs, lists);
  if (words.length === 0) return null;
  return (
    <p className={styles.partNote}>
      Filled in for you for the state report: <strong>{words.join('; ')}</strong>. {doing} the report records that you
      checked them.
      {!inDialog && (
        <>
          {' '}
          <FieldLink targets={['sec-nibrs']}>See them in the NIBRS part</FieldLink>.
        </>
      )}
    </p>
  );
}
