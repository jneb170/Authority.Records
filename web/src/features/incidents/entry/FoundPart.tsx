// What was found, on the page of drugs or a weapon (roadmap 4.13, entry by type, "Drugs or weapon found"): a list of drugs, drug
// equipment and weapons, kept on the page until the one save, and what they were doing with each, once per offense. The rules are in
// found.ts and fills.ts; nothing here decides one.
import { useState } from 'react';
import { Button } from '../../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { propertyLimits } from '../../property/propertyForm';
import { factLimits } from '../../property/reportFacts';
import type { PicklistItem } from '../../../api/lookups';
import { serialProblem } from './CrimeParts';
import type { StagedItem } from './fills';
import {
  activityChoices,
  activityId,
  activityOf,
  activityQuestions,
  amountProblem,
  drugInWords,
  drugsFirst,
  emptyFound,
  foundDescriptions,
  foundLabels,
  foundOffenses,
  isFirearmFound,
  kindOfFound,
  kindsFound,
  measureFits,
  mostCodes,
  notMeasured,
  otherActivities,
  overThreeKinds,
  weaponLabel,
  weaponsFound,
  withActivity,
  withoutFound,
  type FoundAnswers,
  type KindFound,
  type TypedFound,
} from './found';
import { itemNames, takeItemOff } from './startRequest';
import own from './entry.module.css';

/** The line that says a thing typed in is not on the report yet: the page puts the focus here when it holds its save. */
export const foundHoldId = 'entry-found-hold';
const addId = (kind: KindFound) => `entry-found-add-${kind}`;
const fieldId = (field: keyof TypedFound) => `entry-found-${field}`;

/** The name of the fields while one is typed in, and of the button that puts it on the list. */
const typedWords: Readonly<Record<KindFound, { legend: string; add: string; more: string; first: string }>> = {
  drug: { legend: 'A drug', add: 'Add this drug', more: 'Another drug', first: 'Add a drug' },
  equipment: {
    legend: 'Drug equipment',
    add: 'Add this equipment',
    more: 'More drug equipment',
    first: 'Add drug equipment',
  },
  weapon: { legend: 'A weapon', add: 'Add this weapon', more: 'Another weapon', first: 'Add a weapon' },
};
/** The field that takes the focus as a kind opens. */
const firstField: Readonly<Record<KindFound, keyof TypedFound>> = {
  drug: 'drugTypeId',
  equipment: 'value',
  weapon: 'weapon',
};

export interface FoundPartProps {
  answers: FoundAnswers;
  onChange: (changed: Partial<FoundAnswers>) => void;
  /** Whether this user's roles let them put property on a report. */
  canAdd: boolean;
  /** The agency's kinds of drug and measures. */
  drugTypes: readonly PicklistItem[];
  measures: readonly PicklistItem[];
  typing: TypedFound | undefined;
  onTyping: (typing: TypedFound | undefined) => void;
  /** A thing typed in and not added holds the save. */
  typingHeld: boolean;
  /** The offenses whose question holds "Save and submit", and whether nothing being listed does. */
  heldActivities: readonly string[];
  nothingHeld: boolean;
}

export function FoundPart({
  answers,
  onChange,
  canAdd,
  drugTypes,
  measures,
  typing,
  onTyping,
  typingHeld,
  heldActivities,
  nothingHeld,
}: FoundPartProps) {
  const [wrong, setWrong] = useState<{ field: keyof TypedFound; message: string }>();
  const [said, setSaid] = useState('');
  const listed = answers.found;
  const names = itemNames(listed);
  const errorOf = (field: keyof TypedFound) => (wrong?.field === field ? { error: wrong.message } : {});
  const refuse = (field: keyof TypedFound, message: string) => {
    setWrong({ field, message });
    focusWhenPresent(() => document.getElementById(fieldId(field)));
  };
  const set = (changed: Partial<TypedFound>) => {
    if (!typing) return;
    if (wrong && wrong.field in changed) setWrong(undefined);
    onTyping({ ...typing, ...changed });
  };
  const open = (kind: KindFound) => {
    setWrong(undefined);
    onTyping(emptyFound(kind));
    focusWhenPresent(() => document.getElementById(fieldId(firstField[kind])));
  };
  const unknownMeasure = measures.find((m) => m.isActive && m.value === notMeasured);
  const active = drugTypes.filter((d) => d.isActive && d.value !== overThreeKinds);
  const drugsOffered = [
    ...drugsFirst.flatMap((code) => active.filter((d) => d.value === code)),
    ...active.filter((d) => !drugsFirst.includes(d.value)),
  ];

  const drugCode = (id: string) => drugsOffered.find((d) => d.id === id)?.value;
  const measureCode = (id: string) => measures.find((m) => m.id === id)?.value;

  /** The thing as the list holds it, or nothing where a field of it is wrong: that field then has the focus. */
  const entry = (typed: TypedFound): StagedItem | undefined => {
    const bare = { ref: crypto.randomUUID(), make: '', model: '', color: '', value: '', attached: false };
    if (typed.kind === 'drug') {
      const type = drugsOffered.find((d) => d.id === typed.drugTypeId);
      if (!type) return void refuse('drugTypeId', 'Choose the drug, or “Unknown Type Drug”.');
      const amount = typed.notWeighed ? undefined : amountProblem(typed.amount);
      if (amount) return void refuse('amount', amount);
      const measure = typed.notWeighed ? unknownMeasure : measures.find((m) => m.id === typed.measurementId);
      if (!measure) return void refuse('measurementId', 'Choose what the amount is measured in.');
      const drug = {
        typeId: type.id,
        typeCode: type.value,
        measurementId: measure.id,
        measurementCode: measure.value,
        amount: typed.notWeighed ? '' : typed.amount.trim(),
      };
      return { ...bare, descriptionCode: foundDescriptions.drug, descriptionLabel: capital(drugInWords(drug)), drug };
    }
    if (typed.kind === 'equipment') {
      const value = typed.value.trim().replace(/[,$\s]/g, '');
      if (value !== '' && !/^\d+$/.test(value))
        return void refuse('value', 'The value is whole dollars, with no cents.');
      if (Number(value) > factLimits.valueMax)
        return void refuse('value', `The value cannot be more than $${factLimits.valueMax.toLocaleString('en-US')}.`);
      return { ...bare, descriptionCode: foundDescriptions.equipment, descriptionLabel: foundLabels.equipment, value };
    }
    const weapon = weaponsFound.find((w) => w.code === typed.weapon);
    if (!weapon) return void refuse('weapon', 'Choose what kind of weapon it is.');
    const told = isFirearmFound(weapon.code);
    const serial = told ? serialProblem(typed.serialNumber) : undefined;
    if (serial) return void refuse('serialNumber', serial);
    return {
      ...bare,
      descriptionCode: weapon.description,
      descriptionLabel: weapon.label,
      weapon: weapon.code,
      ...(told && { make: typed.make, model: typed.model, serialNumber: typed.serialNumber.trim() }),
    };
  };
  const add = () => {
    const item = typing && entry(typing);
    if (!item || !typing) return;
    const found = [...listed, item];
    onChange({ found });
    setWrong(undefined);
    setSaid(`${itemNames(found).get(item.ref) ?? item.descriptionLabel} added.`);
    onTyping(undefined);
    focusWhenPresent(() => document.getElementById(addId(typing.kind)));
  };
  // Enter in a field adds the thing; it must not reach the page's form, whose Enter saves. Other keys go on.
  const onKey = (e: { key: string; preventDefault: () => void; continuePropagation: () => void }) => {
    if (e.key !== 'Enter') return e.continuePropagation();
    e.preventDefault();
    add();
  };

  if (!canAdd)
    return (
      <p className={own.quiet}>
        Your roles don’t let you put property on a report. Somebody who may can add what was found once it is saved,
        with its offense in the NIBRS part.
      </p>
    );
  return (
    <div className={own.who}>
      <p role="status" className="sr-only">
        {said}
      </p>
      {listed.length > 0 && (
        <ul className={own.people} aria-label="What was found">
          {listed.map((item) => (
            <li key={item.ref} className={own.person}>
              <span className={own.personName}>
                <strong>{names.get(item.ref) ?? item.descriptionLabel}</strong>
                <span className={own.quiet}>
                  {item.weapon ? ` ${weaponLabel(item.weapon)}` : ''}
                  {item.drug?.measurementCode === notMeasured ? ' amount not known yet' : ''}
                  {!item.weapon && !item.drug
                    ? item.value
                      ? ` $${Number(item.value).toLocaleString('en-US')}`
                      : ' value not known'
                    : ''}
                  {item.serialNumber ? (
                    <>
                      {' · serial number '}
                      <strong className={own.serial}>{item.serialNumber}</strong>
                    </>
                  ) : null}
                  {item.propertyItemId ? ` · on file, No. ${item.recordNumber ?? ''}`.trimEnd() : null}
                </span>
              </span>
              <Button
                variant="quiet"
                onPress={() => {
                  onChange(withoutFound(answers, takeItemOff(listed, item.ref)));
                  setSaid(`${names.get(item.ref) ?? item.descriptionLabel} taken off.`);
                  focusWhenPresent(() =>
                    document.getElementById(typing ? fieldId(firstField[typing.kind]) : addId('drug')),
                  );
                }}
              >
                Take off<span className="sr-only"> {names.get(item.ref) ?? item.descriptionLabel}</span>
              </Button>
            </li>
          ))}
        </ul>
      )}
      {typing ? (
        <fieldset className={own.newPerson}>
          <legend>{typedWords[typing.kind].legend}</legend>
          {typingHeld && (
            <p id={foundHoldId} tabIndex={-1} className={own.entryError}>
              Nothing is saved yet: this is not on the report. Press “{typedWords[typing.kind].add}” or “Don’t add it”,
              and save again.
            </p>
          )}
          <div className={own.newPersonFields}>
            {typing.kind === 'drug' && (
              <>
                <SelectField
                  id={fieldId('drugTypeId')}
                  label="Which drug?"
                  options={drugsOffered.map((d) => ({ id: d.id, label: d.label }))}
                  selectedKey={typing.drugTypeId || null}
                  placeholder="Choose"
                  onSelectionChange={(drugTypeId) => {
                    // "Number of plants" chosen for one drug does not stand for another that is not counted so.
                    const fits = measureFits(measureCode(typing.measurementId), drugCode(drugTypeId));
                    set({ drugTypeId, ...(!fits && { measurementId: '' }) });
                  }}
                  {...errorOf('drugTypeId')}
                />
                {!typing.notWeighed && (
                  <>
                    <TextField
                      id={fieldId('amount')}
                      label="Amount"
                      value={typing.amount}
                      onChange={(amount) => set({ amount })}
                      onKeyDown={onKey}
                      inputMode="decimal"
                      autoComplete="off"
                      maxLength={13}
                      {...errorOf('amount')}
                    />
                    <SelectField
                      id={fieldId('measurementId')}
                      label="Measured in"
                      options={measures
                        .filter((m) => m.isActive && m.value !== notMeasured)
                        .filter((m) => measureFits(m.value, drugCode(typing.drugTypeId)))
                        .map((m) => ({ id: m.id, label: m.label }))}
                      selectedKey={typing.measurementId || null}
                      placeholder="Choose"
                      onSelectionChange={(measurementId) => set({ measurementId })}
                      {...errorOf('measurementId')}
                    />
                  </>
                )}
              </>
            )}
            {typing.kind === 'weapon' && (
              <SelectField
                id={fieldId('weapon')}
                label="What kind of weapon?"
                options={weaponsFound.map((w) => ({ id: w.code, label: w.label }))}
                selectedKey={typing.weapon || null}
                placeholder="Choose"
                onSelectionChange={(weapon) => set({ weapon })}
                {...errorOf('weapon')}
              />
            )}
            {typing.kind === 'weapon' && isFirearmFound(typing.weapon) && (
              <>
                <TextField
                  label="Make"
                  value={typing.make}
                  onChange={(make) => set({ make })}
                  onKeyDown={onKey}
                  maxLength={propertyLimits.make}
                />
                <TextField
                  label="Model"
                  value={typing.model}
                  onChange={(model) => set({ model })}
                  onKeyDown={onKey}
                  maxLength={propertyLimits.model}
                />
                <TextField
                  id={fieldId('serialNumber')}
                  label="Serial number"
                  description="As marked on it. Leave blank if not known."
                  value={typing.serialNumber}
                  onChange={(serialNumber) => set({ serialNumber })}
                  onKeyDown={onKey}
                  maxLength={propertyLimits.serialAsMarked}
                  autoComplete="off"
                  autoCapitalize="characters"
                  spellCheck={false}
                  mono
                  {...errorOf('serialNumber')}
                />
              </>
            )}
            {typing.kind === 'equipment' && (
              <TextField
                id={fieldId('value')}
                label="Value, in dollars"
                description="A pipe, a scale, syringes: say what it is in the narrative. Leave blank if not known."
                value={typing.value}
                onChange={(value) => set({ value })}
                onKeyDown={onKey}
                inputMode="numeric"
                maxLength={12}
                {...errorOf('value')}
              />
            )}
          </div>
          {typing.kind === 'drug' && unknownMeasure && (
            <CheckboxField
              label="Amount not known yet"
              isSelected={typing.notWeighed}
              onChange={(notWeighed) => {
                if (wrong?.field === 'amount' || wrong?.field === 'measurementId') setWrong(undefined);
                set({ notWeighed });
              }}
            />
          )}
          <div className={own.newPersonActions}>
            <Button onPress={add}>{typedWords[typing.kind].add}</Button>
            <Button
              variant="quiet"
              onPress={() => {
                onTyping(undefined);
                setWrong(undefined);
                focusWhenPresent(() => document.getElementById(addId(typing.kind)));
              }}
            >
              Don’t add it
            </Button>
          </div>
        </fieldset>
      ) : (
        <div className={own.newPersonActions}>
          {kindsFound.map(({ id }) => (
            <Button key={id} id={addId(id)} onPress={() => open(id)}>
              {typedWords[id][listed.some((i) => kindOfFound(i) === id) ? 'more' : 'first']}
            </Button>
          ))}
        </div>
      )}
      {nothingHeld && listed.length === 0 && (
        <p className={own.entryError}>List what was found before the report is submitted.</p>
      )}
      {foundOffenses(answers).map((code) => (
        <ActivityQuestion
          key={code}
          offenseCode={code}
          chosen={activityOf(answers, code)}
          onChange={(activity, on) => onChange({ activities: withActivity(answers, code, activity, on) })}
          isHeld={heldActivities.includes(code)}
        />
      ))}
    </div>
  );
}

const capital = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** "What were they doing with it?" (data element 12) of one offense: up to three answers, none chosen ahead. */
function ActivityQuestion({
  offenseCode,
  chosen,
  onChange,
  isHeld,
}: {
  offenseCode: string;
  chosen: readonly string[];
  onChange: (activity: string, on: boolean) => void;
  isHeld: boolean;
}) {
  const [opened, setOpened] = useState(false);
  const all = opened || otherActivities.some((o) => chosen.includes(o.code));
  const full = chosen.length >= mostCodes;
  const errorId = `${activityId(offenseCode)}-error`;
  const isWrong = isHeld && chosen.length === 0;
  return (
    <fieldset
      id={activityId(offenseCode)}
      tabIndex={-1}
      className={own.activities}
      aria-describedby={isWrong ? errorId : undefined}
    >
      <legend>{activityQuestions[offenseCode]}</legend>
      {isWrong && (
        <p id={errorId} className={own.entryError}>
          Answer this before the report is submitted.
        </p>
      )}
      {[...activityChoices, ...(all ? otherActivities : [])].map(({ code, label }) => (
        <CheckboxField
          key={code}
          label={label}
          isSelected={chosen.includes(code)}
          isDisabled={full && !chosen.includes(code)}
          onChange={(on) => onChange(code, on)}
        />
      ))}
      {!all && (
        <Button variant="quiet" onPress={() => setOpened(true)}>
          Something else<span className="sr-only">: {activityQuestions[offenseCode]}</span>
        </Button>
      )}
      {full && <p className={own.quiet}>The state report takes three at most.</p>}
    </fieldset>
  );
}
