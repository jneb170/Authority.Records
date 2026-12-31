// The family violence section on the entry page (roadmap 4.13, entry by type, E15): the question first on an assault, the rest of
// the section on its own card, and what holds the save or was refused. The questions are the saved report's own
// (FamilyViolenceFields.tsx), and what they hold is in violence.ts. Nothing here answers one of them.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { AgencySettings } from '../../../api/agency';
import type { ApiProblem } from '../../../api/problems';
import { fieldId } from '../../../components/form';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { FamilyViolenceAnswer, FamilyViolenceFields } from '../FamilyViolenceFields';
import { checkSection, errorsLeft, isConcern, noTakesAway, type TypedSection } from '../familyViolence';
import type { StagedPerson } from './startRequest';
import {
  holdSection,
  joinedSection,
  listable,
  noSection,
  refusedSection,
  sectionNow,
  sectionRecord,
  violenceForEntryQuery,
  violencePart,
  type HeldSection,
  type ViolencePart,
} from './violence';
import own from './entry.module.css';

export const violenceTitleId = 'entry-violence-title';
const formId = 'entry-family-violence';
/** The question of the page, before the report has a section to ask it. */
export const familyViolenceQuestionId = fieldId(formId, 'answer');

type Roles = readonly { id: string; value: string; label: string }[];

/** The section as the page holds it, from the question to what a save sends and what a refusal said. */
export function useViolenceSection({
  isAsked,
  people,
  roles,
  settings,
}: {
  /** The page has a place for the question: it is read what the agency's section asks. */
  isAsked: boolean;
  people: readonly StagedPerson[];
  roles: Roles;
  settings: AgencySettings;
}) {
  const [held, setHeld] = useState<HeldSection>(noSection);
  const { data: asks, error: loadError } = useQuery({ ...violenceForEntryQuery, enabled: isAsked });
  const [errors, setErrors] = useState<Record<string, string>>({});
  // What was refused and names no field of the section.
  const [refused, setRefused] = useState<string[]>([]);
  const [askTwice, setAskTwice] = useState<readonly string[]>([]);
  const list = listable(people, roles);
  const typed = sectionNow(held, list);
  const change = (next: (typed: TypedSection) => TypedSection, ...keys: string[]) => {
    const after = holdSection(held, list, next(typed));
    setHeld(after);
    setErrors((e) => errorsLeft(e, typed, sectionNow(after, list), keys));
    setRefused([]);
  };
  const say = (found: Record<string, string>) => {
    setErrors(found);
    const [first] = Object.keys(found);
    return first === undefined ? undefined : fieldId(formId, first);
  };
  return {
    held,
    asks,
    /** Only where there is nothing to ask from: a read again that failed leaves the question standing, and it is asked. */
    loadError: asks ? null : loadError,
    typed,
    errors,
    refused,
    askTwice,
    change,
    record: asks && sectionRecord(asks, list),
    names: new Map(people.map((p) => [p.ref, p.label])),
    /** The part of the save, of the people as a duplicate question's answers left them. */
    partOf: (all: readonly StagedPerson[]): ViolencePart | undefined =>
      violencePart(asks, joinedSection(held, all, typed.listed), listable(all, roles)),
    /** The entries that went into another one, as the same record on file. */
    join: (all: readonly StagedPerson[]) => setHeld((h) => joinedSection(h, all, typed.listed)),
    /** What the answers given still lack, said on their fields: the id of the first of them, or undefined. */
    check: () => {
      setRefused([]);
      // Not answered at all, nothing of the section is saved, and a draft goes without it.
      return say(asks && held.answer !== '' ? checkSection(sectionRecord(asks, list), typed, settings) : {});
    },
    /** A refusal that names the section's fields, said on them: the id of what takes the focus. */
    refuse: (problem: ApiProblem, sent: ViolencePart) => {
      const found = refusedSection(problem, sent);
      setRefused(found?.other ?? []);
      setAskTwice(found?.twice ?? []);
      return say(found?.errors ?? {}) ?? violenceTitleId;
    },
  };
}
export type ViolenceOnPage = ReturnType<typeof useViolenceSection>;

/** "Is this family violence?", as it stands on an assault's page: first, and never chosen ahead. */
export function ViolenceQuestion({ violence, error }: { violence: ViolenceOnPage; error?: string | undefined }) {
  const { record, typed, errors, change, loadError } = violence;
  if (!record)
    return loadError ? (
      <>
        <ProblemMessage error={loadError} action="Could not load the family violence question" />
        <p className={own.quiet}>Answer it on the report once it is saved.</p>
      </>
    ) : (
      <p aria-busy="true">Loading the family violence question…</p>
    );
  return (
    <FamilyViolenceAnswer
      formId={formId}
      record={record}
      typed={typed}
      errors={error && typed.answer === '' ? { answer: error } : errors}
      onChange={change}
    />
  );
}

/** Whether anything of the section is left to ask: with a "no" that is the written notice alone, of somebody on the page. */
export const asksMore = ({ typed, record }: ViolenceOnPage) =>
  isConcern(typed.answer) || (typed.answer === 'No' && (record?.people.length ?? 0) > 0);

/** The rest of the section, on its own card. */
export function ViolenceRest({
  violence,
  settings,
  hasQuestion,
}: {
  violence: ViolenceOnPage;
  settings: AgencySettings;
  /** The question stands on this card too: every page but an assault's. */
  hasQuestion: boolean;
}) {
  const { record, typed, errors, refused, askTwice, change, names } = violence;
  return (
    <div className={own.done}>
      {refused.length > 0 && (
        <StatusMessage kind="error" title="Not saved">
          {refused.map((text) => (
            <p key={text}>{text}</p>
          ))}
        </StatusMessage>
      )}
      {hasQuestion && <ViolenceQuestion violence={violence} />}
      {/* Under a "no" somebody no longer listed keeps their answers here, and they are not saved either. */}
      {noTakesAway({ ...typed, listed: record?.people.map((p) => p.involvementId) ?? typed.listed }) && (
        <StatusMessage kind="warning">
          Only the written notice is saved with a &ldquo;no&rdquo;. The rest of what you answered here is not.
        </StatusMessage>
      )}
      {record && asksMore(violence) && (
        <FamilyViolenceFields
          formId={formId}
          record={record}
          typed={typed}
          errors={errors}
          onChange={change}
          names={names}
          settings={settings}
          askTwice={askTwice}
          peoplePart="Who"
        />
      )}
    </div>
  );
}
