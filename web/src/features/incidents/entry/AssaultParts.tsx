// The questions of an assault (roadmap 4.13, entry by type, "Assault or family violence"), on the entry page and in "Change type":
// what they did, how each victim knows each suspect, the injuries, the weapon or force, and the circumstances of an aggravated
// one. Each is asked in plain words and is one code of the state report (assault.ts). None of them works out another.
import { ChoiceField } from '../../../components/ChoiceField';
import { CheckboxField, SelectField } from '../../../components/fields';
import { kindWords } from '../../../components/entryWords';
import type { NibrsCodeList, NibrsCodeLists } from '../nibrs/api';
import { boxOffered, toggleValue } from '../nibrs/forms';
import {
  aggravatedAssault,
  asksCircumstances,
  asksWeaponAndInjury,
  fromFullList,
  injuriesAsked,
  kindsOfAssault,
  mostCircumstances,
  mostInjuries,
  mostWeapons,
  pairKey,
  saysNone,
  waysKnown,
  weaponCodes,
  weaponsAsked,
  withCode,
  type AssaultAnswers,
  type CodedChoice,
  type KindOfAssault,
} from './assault';
import own from './entry.module.css';

export const whatTheyDidId = 'entry-what-they-did';

/** "What did they do?", where the type has not chosen one: the officer chooses the class, and nothing else on the page changes it. */
export function WhatTheyDid({
  value,
  onChange,
  error,
}: {
  value: AssaultAnswers['whatTheyDid'];
  onChange: (value: KindOfAssault) => void;
  error?: string | undefined;
}) {
  return (
    <ChoiceField
      id={whatTheyDidId}
      label="What did they do?"
      options={kindsOfAssault.map((k) => ({ id: k.id, label: kindWords('Assault', k.id) }))}
      value={value}
      onChange={(kind) => onChange(kind as KindOfAssault)}
      error={value === '' ? error : undefined}
    />
  );
}

/** A person of the page, by its key, as the page names them. */
export interface Named {
  ref: string;
  label: string;
}

interface PartProps {
  answers: AssaultAnswers;
  onChange: (changed: Partial<AssaultAnswers>) => void;
  /** The state's own lists, with every code; undefined while they are read. */
  lists: NibrsCodeLists | undefined;
}

/** The codes of a state list that the page's plain choices do not hold, for "another answer". */
const restOf = (list: NibrsCodeList | undefined, asked: readonly CodedChoice[]) =>
  (list?.codes ?? [])
    .filter((c) => !asked.some((a) => a.code === c.code))
    .map((c) => ({ id: c.code, label: `${c.meaning} (${c.code})` }));

/** Taking an answer back: offered only once there is one. */
const notAnswered = { id: '', label: 'Not answered' };

/**
 * "How does the victim know them?": for each victim and each suspect, what the victim is to that suspect. Somebody who is both
 * is not asked about themselves.
 */
export function HowTheyKnow({
  answers,
  onChange,
  lists,
  victims,
  suspects,
}: PartProps & { victims: readonly Named[]; suspects: readonly Named[] }) {
  const pairs = victims.flatMap((victim) =>
    suspects.filter((s) => s.ref !== victim.ref).map((suspect) => ({ victim, suspect })),
  );
  if (pairs.length === 0) return null;
  return (
    <div className={own.pairs}>
      {pairs.map(({ victim, suspect }) => {
        const key = pairKey(victim.ref, suspect.ref);
        const said = answers.known[key] ?? '';
        const label =
          pairs.length === 1 ? 'How does the victim know them?' : `How does ${victim.label} know ${suspect.label}?`;
        return (
          <div key={key} className={own.pair}>
            <SelectField
              id={`entry-known-${victim.ref}-${suspect.ref}`}
              label={label}
              options={[
                ...(said ? [notAnswered] : []),
                ...waysKnown.map((w) => ({ id: w.code, label: w.label })),
                { id: fromFullList, label: 'Another answer, from the state’s full list' },
              ]}
              selectedKey={said || null}
              placeholder="Choose"
              onSelectionChange={(code) => onChange({ known: { ...answers.known, [key]: code } })}
            />
            {said === fromFullList && (
              <SelectField
                id={`entry-known-other-${victim.ref}-${suspect.ref}`}
                label={pairs.length === 1 ? 'Which answer?' : `Which answer, for ${victim.label} and ${suspect.label}?`}
                options={restOf(lists?.relationship, waysKnown)}
                selectedKey={answers.knownOther[key] || null}
                placeholder="Choose"
                onSelectionChange={(code) => onChange({ knownOther: { ...answers.knownOther, [key]: code } })}
              />
            )}
          </div>
        );
      })}
    </div>
  );
}

/** Boxes of which several may be ticked, with the question over them. One that cannot be added any more is closed. */
function Boxes({
  id,
  legend,
  note,
  options,
  isTicked,
  isOffered,
  onToggle,
}: {
  id: string;
  legend: string;
  note?: string | undefined;
  options: readonly CodedChoice[];
  isTicked: (code: string) => boolean;
  isOffered: (code: string) => boolean;
  onToggle: (code: string, on: boolean) => void;
}) {
  return (
    <fieldset id={id} tabIndex={-1} className={own.described}>
      <legend>{legend}</legend>
      <div className={own.boxes}>
        {options.map((o) => (
          <CheckboxField
            key={o.code}
            label={o.label}
            isSelected={isTicked(o.code)}
            isDisabled={!isTicked(o.code) && !isOffered(o.code)}
            onChange={(on) => onToggle(o.code, on)}
          />
        ))}
      </div>
      {note && <p className={own.quiet}>{note}</p>}
    </fieldset>
  );
}

/** The boxes of one of the page's plain lists: "None" stands alone, and no more are ticked than the state report takes. */
function PlainBoxes({
  chosen,
  most,
  taken = chosen.length,
  onChange,
  ...rest
}: {
  id: string;
  legend: string;
  options: readonly CodedChoice[];
  chosen: readonly string[];
  most: number;
  /** How many of the most are used, where one is chosen outside these boxes. */
  taken?: number;
  onChange: (codes: string[]) => void;
}) {
  const isFull = taken >= most;
  const isNone = chosen.some(saysNone);
  return (
    <Boxes
      {...rest}
      note={isFull && !isNone ? `The state report takes ${most} at most.` : undefined}
      isTicked={(code) => chosen.includes(code)}
      isOffered={(code) => !isFull || isNone || saysNone(code)}
      onToggle={(code, on) => onChange(withCode(chosen, code, on, most))}
    />
  );
}

/** "Was {victim} hurt?", for each victim, where the offense asks it (33). */
export function InjuryPart({ answers, onChange, victims }: Omit<PartProps, 'lists'> & { victims: readonly Named[] }) {
  return victims.map((v) => (
    <PlainBoxes
      key={v.ref}
      id={`entry-injury-${v.ref}`}
      legend={`Was ${v.label} hurt?`}
      options={injuriesAsked}
      chosen={answers.injuries[v.ref] ?? []}
      most={mostInjuries}
      onChange={(codes) => onChange({ injuries: { ...answers.injuries, [v.ref]: codes } })}
    />
  ));
}

/** "Was a weapon or force used?", the commonest answers as boxes and the state's full list for one more. */
export function WeaponPart({ answers, onChange, lists }: PartProps) {
  const taken = weaponCodes(answers);
  // One already chosen stays offered, so that it can be taken back.
  const asksOther = answers.otherWeapon !== '' || (!answers.weapons.some(saysNone) && taken.length < mostWeapons);
  return (
    <>
      <PlainBoxes
        id="entry-weapon"
        legend="Was a weapon or force used?"
        options={weaponsAsked}
        chosen={answers.weapons}
        most={mostWeapons}
        taken={taken.length}
        onChange={(weapons) =>
          // "None" stands alone, beside one of the full list too.
          onChange({ weapons, ...(weapons.some(saysNone) && { otherWeapon: '' }) })
        }
      />
      {asksOther && (
        <SelectField
          id="entry-weapon-other"
          label="Something else, from the state’s full list"
          options={[...(answers.otherWeapon ? [notAnswered] : []), ...restOf(lists?.weaponForce, weaponsAsked)]}
          selectedKey={answers.otherWeapon || null}
          placeholder="Choose, if none of these fits"
          onSelectionChange={(otherWeapon) => onChange({ otherWeapon })}
        />
      )}
    </>
  );
}

/** The circumstances of an aggravated assault (31), for each victim: always the officer's own, never filled in. */
export function CircumstancesPart({ answers, onChange, lists, victims }: PartProps & { victims: readonly Named[] }) {
  const allowed = lists?.offenses.find((o) => o.code === aggravatedAssault)?.circumstances ?? [];
  if (!lists || allowed.length === 0) return null;
  const list: NibrsCodeList = {
    ...lists.circumstances,
    maxValues: Math.min(lists.circumstances.maxValues, mostCircumstances),
    codes: lists.circumstances.codes.filter((c) => allowed.includes(c.code)),
  };
  return victims.map((v) => {
    const chosen = answers.circumstances[v.ref] ?? [];
    return (
      <Boxes
        key={v.ref}
        id={`entry-circumstances-${v.ref}`}
        legend={victims.length === 1 ? 'What led to it?' : `What led to it, for ${v.label}?`}
        note={`Asked by the state report of an aggravated assault: ${list.maxValues} at most.`}
        options={list.codes.map((c) => ({ code: c.code, label: `${c.meaning} (${c.code})` }))}
        isTicked={(code) => chosen.includes(code)}
        isOffered={(code) => boxOffered(chosen, code, list)}
        onToggle={(code, on) =>
          onChange({ circumstances: { ...answers.circumstances, [v.ref]: toggleValue(chosen, code, on, list) } })
        }
      />
    );
  });
}

/** Whether the page has anything to ask about what was done: with a threat the type chose ahead there is nothing. */
export const asksWhatWasDone = (typeKind: string | null | undefined, offenseCodes: readonly string[]) =>
  !typeKind || asksWeaponAndInjury(offenseCodes);

/** Everything under "What they did", in the page's order. */
export function DonePart({
  answers,
  onChange,
  lists,
  victims,
  typeKind,
  offenseCodes,
  error,
  breathingNote,
}: PartProps & {
  /** The people who are victims: a business is not the victim of an assault. */
  victims: readonly Named[];
  /** The kind the type chose ahead. */
  typeKind: string | null | undefined;
  offenseCodes: readonly string[];
  /** Why "What did they do?" holds the save. */
  error: string | undefined;
  /** The family violence section says breathing or circulation was impeded, beside a simple assault. */
  breathingNote: boolean;
}) {
  const parts = { answers, onChange, lists, victims };
  return (
    <div className={own.done}>
      {!typeKind && (
        <WhatTheyDid value={answers.whatTheyDid} onChange={(whatTheyDid) => onChange({ whatTheyDid })} error={error} />
      )}
      {breathingNote && (
        <p role="status" className={own.noted}>
          Under Family violence you answered that breathing or circulation was impeded. “
          {kindWords('Assault', 'ChokedOrSeriousRisk')}” is an answer of its own
          {typeKind ? ', under another type' : ' here'}. Check which one fits: the page changes neither by itself.
        </p>
      )}
      {asksWeaponAndInjury(offenseCodes) && (
        <>
          <InjuryPart {...parts} />
          <WeaponPart {...parts} />
        </>
      )}
      {asksCircumstances(offenseCodes) && <CircumstancesPart {...parts} />}
    </div>
  );
}
