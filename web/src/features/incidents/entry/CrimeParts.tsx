// A crime pattern's own parts of the entry page (roadmap 4.13, entry by type, "Vehicle burglary", "Theft", E12 to E16): what
// was taken, kept on the page until the one save, and the block "For the state report", which stands above the bar and never
// folds. The block says line by line what the page filled in for the officer to check, apart from what the officer
// chose, and asks what is never filled in: bias, once per offense. The rules are in fills.ts; nothing here decides one.
import { useId, useState } from 'react';
import { Button } from '../../../components/Button';
import { ChoiceField, yesNo } from '../../../components/ChoiceField';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { kindWords } from '../../../components/entryWords';
import { Dd, StandIn } from '../../../components/Value';
import { normalizeNumber, propertyLimits } from '../../property/propertyForm';
import { dateIssues, factLimits } from '../../property/reportFacts';
import type { NibrsCodeList, NibrsCodeLists } from '../nibrs/api';
import { formatCalendarDate } from '../people';
import {
  answersAboutOffense,
  asksForce,
  asksPremises,
  asksTaken,
  attachedAhead,
  biasAskedOf,
  biasKey,
  cargoAsked,
  codes,
  crimeOffenses,
  isMotorVehicle,
  isStructure,
  itemGoesWith,
  itemsHeld,
  kindsOfTheft,
  nobodyGotAnything,
  noBiasAnswer,
  robberyBeside,
  savesItems,
  takenAnswer,
  takesPlace,
  whyNoOffense,
  withItems,
  type BiasAnswer,
  type Crime,
  type CrimeAnswers,
  type FillContext,
  type KindOfTheft,
  type ItemsOf,
  type ListingCrime,
  type OpenQuestion,
  type OwnAnswers,
  type StagedItem,
  type StateAnswers,
  type TakingCrime,
} from './fills';
import { asksCircumstances, asksWeaponAndInjury, holdsAssault, notAskedOf } from './assault';
import { holdsBurglary } from './burglary';
import { activityId, foundTitleId, holdsFound } from './found';
import { hasNoValue, isPaperOrNumber, kindsOfFraud, type KindOfFraud } from './fraud';
import { whatTheyDidId } from './AssaultParts';
import { premisesId } from './BurglaryParts';
import { hasVehicle, isFound, vehicleClass, vehicleTheft } from './stolenVehicle';
import { ownMotorId, ownMotorQuestion, permissionId, permissionText } from './VehiclePart';
import { familyViolenceQuestionId } from './ViolencePart';
import { listed as listedWords } from './sentences';
import { itemLabel, itemNames, takeItemOff } from './startRequest';
import own from './entry.module.css';

/** An item being typed in and not yet on the page's list: it holds the save, as a person typed in does. */
export interface TypedItem {
  descriptionCode: string;
  make: string;
  model: string;
  color: string;
  value: string;
  /** As marked on the item, or empty where it has none or nobody knows it. */
  serialNumber: string;
  /** "Was it attached to the car?", once the officer answered it; until then it follows the kind of item. */
  attached?: boolean | undefined;
  /** "It has been recovered", and the calendar date it was. */
  recovered?: boolean | undefined;
  recoveredOn?: string | undefined;
}
export const emptyItem: TypedItem = {
  descriptionCode: '',
  make: '',
  model: '',
  color: '',
  value: '',
  serialNumber: '',
};
export const holdsTypedItem = (typed: TypedItem | undefined) =>
  typed !== undefined &&
  (typed.recovered === true ||
    [typed.descriptionCode, typed.make, typed.model, typed.color, typed.value, typed.serialNumber].some((v) =>
      v.trim(),
    ));

/** What is wrong with a serial number as typed, by the property form's own rules (PropertyItemDetailsValidator). */
export function serialProblem(typed: string): string | undefined {
  if (typed.trim() === '') return undefined;
  const compared = normalizeNumber(typed);
  if (!compared) return 'A serial number has at least one letter or digit. Leave it blank if there is none.';
  if (compared.length > propertyLimits.serial)
    return `A serial number cannot have more than ${propertyLimits.serial} letters and digits.`;
  return undefined;
}

/** The line that says an item typed in is not on the report yet: the page puts the focus here when it holds its save. */
export const itemHoldId = 'entry-item-hold';
export const takenQuestionId = 'entry-anything-taken';
/** What one item is called on each page: what was taken, what was lost in a fraud, and what was damaged. */
const takenLabels = {
  title: 'What was taken',
  kind: 'Kind of item',
  value: 'Value, in dollars',
};
const lostLabels = {
  title: 'What was lost',
  kind: 'Kind of item',
  value: 'How much, in dollars',
};
const damagedLabels = {
  title: 'What was damaged',
  kind: 'Kind of thing',
  value: 'Cost to repair or replace, in dollars',
};
const foundPropertyLabels = {
  title: 'What was found',
  kind: 'Kind of item',
  value: 'Value, in dollars',
};
/** The words of each page's list. */
export const itemLabels = (of: ItemsOf) =>
  of === 'Vandalism'
    ? damagedLabels
    : of === 'Fraud'
      ? lostLabels
      : of === 'FoundProperty'
        ? foundPropertyLabels
        : takenLabels;
const addItemId = 'entry-add-item';
const usingId = 'entry-suspected-of-using';
const kindOfTheftId = 'entry-kind-of-theft';
const kindOfFraudId = 'entry-kind-of-fraud';
const forceId = 'entry-force';

/** Whether anything was taken: on a theft also the pattern's one plain question for attempted or completed (data element 7). */
export const takenQuestion: Record<TakingCrime, string> = {
  VehicleBurglary: 'Was anything taken?',
  Theft: 'Did they get away with anything?',
  Burglary: 'Was anything taken?',
  Fraud: 'Did they get the money or the goods?',
};

/** What answers "attempted or completed" for each crime that is asked, in the page's words. */
const outcomeAskedBy: Record<Exclude<Crime, 'Assault'>, string> = {
  VehicleBurglary: 'Answer “Was anything taken?” above.',
  Theft: 'Answer “Did they get away with anything?” above.',
  Burglary: 'Answer “Did they get in?” above.',
  Vandalism: 'List what was damaged, above.',
  Fraud: 'Answer “Did they get the money or the goods?” above.',
  StolenVehicle: 'Answer “Did they take the vehicle?” above.',
  DrugsOrWeapon: 'List what was found, above.',
};

/** The question about who did it, and who it is asked of: whoever had what was found, or whoever did it. */
const didItLabels = {
  asks: 'Do we know who did it?',
  nobody: 'Nobody saw anyone',
};
const hadItLabels = {
  asks: 'Do we know who had it?',
  nobody: 'Nobody was there, and nobody was seen',
};
export const whoLabels = (crime: Crime) => (crime === 'DrugsOrWeapon' ? hadItLabels : didItLabels);

/** Property losses (data element 14), as the block names them. */
const stolenLoss = '7';
const recoveredLoss = '5';

const yesNoId = (value: boolean) => (value ? 'yes' : 'no');

const askedText = 'Answer this before the report is submitted.';

export interface TheftPartProps {
  answers: CrimeAnswers;
  onChange: (answers: CrimeAnswers) => void;
  ctx: FillContext;
  /** The questions that hold "Save and submit", once it was pressed. */
  held: readonly OpenQuestion[];
  /** A type for a theft from a car, which asks what was attached to it: offered where the officer says it was from one. */
  vehicleBurglary?: { name: string; onChoose: () => void } | undefined;
  /** What is said at a question that holds the press, where the press is another one than "Save and submit". */
  heldText?: string;
}

/** "What kind of theft?", where the type has not chosen one, and the line to robbery. */
export function TheftPart({ answers, onChange, ctx, held, vehicleBurglary, heldText = askedText }: TheftPartProps) {
  const offenseCodes = crimeOffenses('Theft', answers, ctx);
  const isHeld = (ask: OpenQuestion['ask']) => held.some((q) => q.ask === ask);
  return (
    <>
      {!ctx.typeKind && (
        <ChoiceField
          id={kindOfTheftId}
          label="What kind of theft?"
          options={kindsOfTheft.map((k) => ({ id: k.id, label: kindWords('Theft', k.id) }))}
          value={answers.kindOfTheft}
          onChange={(kind) => onChange({ ...answers, kindOfTheft: kind as KindOfTheft })}
          error={isHeld('kind') && answers.kindOfTheft === '' ? heldText : undefined}
        />
      )}
      {!ctx.typeKind && answers.kindOfTheft === 'FromVehicle' && vehicleBurglary && (
        <p className={own.quiet}>
          “{vehicleBurglary.name}” asks what was attached to the car too. What you entered is kept.{' '}
          <Button variant="quiet" onPress={vehicleBurglary.onChoose}>
            Change to {vehicleBurglary.name}
          </Button>
        </p>
      )}
      {asksForce('Theft', offenseCodes, answers.force) && (
        <ForceQuestion answers={answers} onChange={onChange} error={isHeld('force') ? heldText : undefined} />
      )}
    </>
  );
}

/** "What kind of fraud?", where the type has not chosen one. */
export function FraudKind({
  value,
  onChange,
  error,
}: {
  value: CrimeAnswers['kindOfFraud'];
  onChange: (kind: KindOfFraud) => void;
  error?: string | undefined;
}) {
  return (
    <ChoiceField
      id={kindOfFraudId}
      label="What kind of fraud?"
      description="Where more than one fits, choose the one that says most: a card used by phone is a card."
      options={kindsOfFraud.map((k) => ({ id: k.id, label: kindWords('Fraud', k.id) }))}
      value={value}
      onChange={(kind) => onChange(kind as KindOfFraud)}
      error={value === '' ? error : undefined}
    />
  );
}

/** The line to robbery. A page but a theft's asks it only where it was answered before the type was changed. */
export function ForceQuestion({
  crime = 'Theft',
  answers,
  onChange,
  error,
}: Pick<TheftPartProps, 'answers' | 'onChange'> & { crime?: Crime; error?: string | undefined }) {
  return (
    <ChoiceField
      id={forceId}
      label="Was any force or threat used, or did the victim resist?"
      options={yesNo}
      value={answers.force}
      onChange={(force) => onChange({ ...answers, force: force as CrimeAnswers['force'] })}
      description={
        answers.force !== 'yes' ? undefined : robberyBeside(crime, answers) ? robberyBesideText : robberyText
      }
      error={answers.force === '' ? error : undefined}
    />
  );
}

/** What the page says in place of an offense, with force or a threat: a robbery is never filled in. */
export const robberyText =
  'With force or a threat this is a robbery for the state report. Choose the offense in the NIBRS part.';

/** And beside a burglary's, which is filed: the robbery is owed too, with what the state asks of one (data elements 24, 25, 13, 33 and 35). */
export const robberyBesideText =
  'The burglary is filled in, and force or a threat against a person is a robbery beside it. Add the robbery (120) in the NIBRS part once the report is saved: its victim is a person, with any injury, the weapon or force, and how they know the suspect.';

export interface TakenPartProps {
  /** Of vandalism it is what was damaged, and of found property what was found, with no question first: that is what is reported. */
  crime: ListingCrime | 'FoundProperty';
  /** Whether this person may put property on a report. Without it the question is asked, and no item is offered. */
  canAdd: boolean;
  answers: CrimeAnswers;
  onChange: (answers: CrimeAnswers) => void;
  /** The agency's property descriptions (data element 15), by code. */
  descriptions: readonly { value: string; label: string }[];
  /** The offenses the page is about: an item listed before the kind of theft was changed may be one they do not take. */
  offenseCodes: readonly string[];
  /** What a date recovered is held to; left out where the agency has no role for a recovered item, and none is offered. */
  recovery: { today: string; occurredOn: string | undefined } | undefined;
  typing: TypedItem | undefined;
  onTyping: (typing: TypedItem | undefined) => void;
  typingHeld: boolean;
}

/** "Was anything taken?" and the items, on a vehicle burglary each with "Was it attached to the car?"; or what was damaged. */
export function TakenPart({
  crime,
  canAdd,
  answers,
  onChange,
  descriptions,
  offenseCodes,
  recovery,
  typing: typedNow,
  onTyping,
  typingHeld,
}: TakenPartProps) {
  const kindId = useId();
  const listed = itemsHeld(crime, answers);
  const damaged = crime === 'Vandalism';
  const found = crime === 'FoundProperty';
  const fraud = crime === 'Fraud';
  // Where money, a card and an identity are among the commonest things: their number is never asked for.
  const hasPapers = fraud || found;
  const labels = itemLabels(crime);
  // Whether what is listed is saved: with nothing taken it stays on the page, which says that it is not.
  const saved = savesItems(crime, answers);
  const answer = asksTaken(crime) ? takenAnswer(crime, answers) : '';
  // Damage, or what was found, is why the report is written, so its first item's fields stand open; nothing is typed in them yet.
  const opensFirst = damaged || found;
  const typing = typedNow ?? (opensFirst && canAdd && listed.length === 0 ? emptyItem : undefined);
  const asksAttached = crime === 'VehicleBurglary';
  const [wrong, setWrong] = useState<{
    field: 'descriptionCode' | 'value' | 'serialNumber' | 'recoveredOn';
    says: string;
  }>();
  const [said, setSaid] = useState('');
  const valueId = useId();
  const serialId = useId();
  const recoveredId = useId();
  // A vehicle's VIN is on its own record and a building has no such facts, so neither is asked for them. What was typed before
  // the kind was chosen stays in view: it is never dropped unsaid, and its field does not go from under the cursor once emptied.
  const [stays, setStays] = useState<readonly string[]>([]);
  // The kind the field shows: one chosen under another type of report may be off this one's list, and then none is.
  const kind = descriptions.find((d) => d.value === typing?.descriptionCode)?.value ?? '';
  // Money, a card or an identity lost in a fraud has none of them either: what is on it is a number the page does not ask for.
  const ofBuilding = isStructure(kind) || (hasPapers && isPaperOrNumber(kind));
  const asksSerial =
    typing !== undefined &&
    (typing.serialNumber !== '' || stays.includes('serialNumber') || !(ofBuilding || isMotorVehicle(kind)));
  const asksOf = (field: 'make' | 'model' | 'color') => !ofBuilding || typing?.[field] !== '' || stays.includes(field);
  const set = (field: keyof TypedItem) => (value: string) => {
    if (!typing) return;
    if (wrong?.field === field) setWrong(undefined);
    onTyping({ ...typing, [field]: value });
  };
  /** What is wrong is said on its field, which takes the focus: so it is read out too. */
  const refuse = (field: NonNullable<typeof wrong>['field'], says: string) => {
    setWrong({ field, says });
    const id = { descriptionCode: kindId, value: valueId, serialNumber: serialId, recoveredOn: recoveredId }[field];
    focusWhenPresent(() => document.getElementById(id));
  };
  const errorOf = (field: NonNullable<typeof wrong>['field']) =>
    wrong?.field === field ? { error: wrong.says } : undefined;
  // The state counts a card or an identity at nothing: what was got with it is an item of its own.
  const asksValue = !(hasPapers && hasNoValue(kind)) || (typing?.value ?? '') !== '' || stays.includes('value');
  const names = itemNames(listed);
  const typed = holdsTypedItem(typing);
  const attached = typing ? (typing.attached ?? attachedAhead(typing.descriptionCode)) : false;
  /** What is wrong with a date recovered, by the property part's own rules. */
  const recoveryProblem = (date: string) =>
    recovery && dateIssues(date, 'recovered', recovery.today, recovery.occurredOn, () => true)[0];
  const label = (code: string) => descriptions.find((d) => d.value === code)?.label ?? code;

  const add = () => {
    if (!typing) return;
    // One chosen under another type of report may be off this one's list: the field then shows nothing chosen.
    if (!descriptions.some((d) => d.value === typing.descriptionCode))
      return refuse(
        'descriptionCode',
        damaged ? 'Choose what kind of thing it is.' : 'Choose what kind of item it is.',
      );
    const value = typing.value.trim().replace(/[,$\s]/g, '');
    if (value !== '' && !/^\d+$/.test(value))
      return refuse('value', `The ${damaged ? 'cost' : 'value'} is whole dollars, with no cents.`);
    if (Number(value) > factLimits.valueMax)
      return refuse(
        'value',
        `The ${damaged ? 'cost' : 'value'} cannot be more than $${factLimits.valueMax.toLocaleString('en-US')}.`,
      );
    const serialError =
      typing.serialNumber.trim() !== '' && isMotorVehicle(typing.descriptionCode)
        ? 'A vehicle’s VIN goes on the vehicle’s own record, after the first save. Leave this blank.'
        : serialProblem(typing.serialNumber);
    if (serialError) return refuse('serialNumber', serialError);
    const recoveredOn = typing.recovered ? (typing.recoveredOn ?? '') : undefined;
    const dateError = recoveredOn === undefined ? undefined : recoveryProblem(recoveredOn);
    if (dateError) return refuse('recoveredOn', dateError);
    const item: StagedItem = {
      ref: crypto.randomUUID(),
      descriptionCode: typing.descriptionCode,
      descriptionLabel: label(typing.descriptionCode),
      make: typing.make,
      model: typing.model,
      color: typing.color,
      value,
      attached,
      serialNumber: typing.serialNumber.trim(),
      recoveredOn,
    };
    const items = [...listed, item];
    onChange(withItems(crime, answers, items));
    setWrong(undefined);
    setSaid(`${itemNames(items).get(item.ref) ?? itemLabel(item)} added.`);
    // Most reports have one item, so the empty fields go. The button for another has the focus: Enter opens them again.
    onTyping(undefined);
    focusWhenPresent(() => document.getElementById(addItemId));
  };
  // Enter in an item's field adds the item; it must not reach the page's form, whose Enter saves. Other keys go on.
  const onKey = (e: { key: string; preventDefault: () => void; continuePropagation: () => void }) => {
    if (e.key !== 'Enter') return e.continuePropagation();
    e.preventDefault();
    add();
  };

  return (
    <div className={own.who}>
      {asksTaken(crime) && crime === 'Burglary' && answers.gotIn === 'no' ? (
        <p id={takenQuestionId} tabIndex={-1} className={own.quiet}>
          They did not get in, so nothing is asked of what was taken.
        </p>
      ) : (
        asksTaken(crime) && (
          <ChoiceField
            id={takenQuestionId}
            label={takenQuestion[crime]}
            description={
              fraud
                ? 'Somebody’s identity or card that they got or used counts: answer Yes, and list it with any money.'
                : undefined
            }
            options={yesNo}
            value={answers.anythingTaken}
            onChange={(value) => {
              onChange({ ...answers, anythingTaken: value as CrimeAnswers['anythingTaken'] });
              if (value === 'yes' && canAdd && listed.length === 0 && !typing) onTyping(emptyItem);
              // With No, what is typed stays, as the items listed do: the line below says that it will not be saved.
              if (value === 'no' && !typed) onTyping(undefined);
            }}
          />
        )
      )}
      <p role="status" className="sr-only">
        {said}
      </p>
      {answer === 'no' && listed.length > 0 && (
        <p className={own.quiet}>
          The {listed.length === 1 ? 'item' : `${listed.length} items`} listed before will not be saved. Answer Yes to
          {answers.anythingTaken === 'yes' ? ' “Did they get in?” to' : ''} keep {listed.length === 1 ? 'it' : 'them'}.
        </p>
      )}
      {answer === 'no' && typed && (
        <p className={own.quiet}>
          The item you were typing will not be saved. Answer Yes{' '}
          {answers.anythingTaken === 'yes' ? 'to “Did they get in?” ' : ''}to go on with it.
        </p>
      )}
      {saved && !canAdd && (
        <p className={own.quiet}>
          Your roles don’t let you put property on a report. Somebody who may can add what was{' '}
          {damaged ? 'damaged' : found ? 'found' : fraud ? 'lost' : 'taken'} once it is saved.
        </p>
      )}
      {saved && canAdd && (
        <>
          {listed.length > 0 && (
            <ul className={own.people} aria-label={labels.title}>
              {listed.map((item) => (
                <li key={item.ref} className={own.person}>
                  <span className={own.personName}>
                    <strong>{names.get(item.ref) ?? itemLabel(item)}</strong>
                    <span className={own.quiet}>
                      {' '}
                      {item.descriptionLabel}
                      {item.value
                        ? ` · $${Number(item.value).toLocaleString('en-US')}`
                        : hasPapers && hasNoValue(item.descriptionCode)
                          ? null
                          : // Nobody is asked what found property is worth to them.
                            !found && ` · ${damaged ? 'cost' : 'value'} not known`}
                      {item.serialNumber ? (
                        <>
                          {' · serial number '}
                          <strong className={own.serial}>{item.serialNumber}</strong>
                        </>
                      ) : null}
                      {item.propertyItemId ? ` · on file, No. ${item.recordNumber ?? ''}`.trimEnd() : null}
                      {item.recoveredOn ? ` · recovered ${formatCalendarDate(item.recoveredOn) ?? ''}` : null}
                    </span>
                    {offenseCodes.length > 0 && !itemGoesWith(item.descriptionCode, offenseCodes) && (
                      <span className={own.itemProblem}>
                        {crime === 'Theft'
                          ? 'The state report takes no item of this kind in this kind of theft. Check the kind of theft, or take the item off.'
                          : 'The state report takes no item of this kind in this offense. Take the item off.'}
                      </span>
                    )}
                    {item.recoveredOn && recoveryProblem(item.recoveredOn) && (
                      <span className={own.itemProblem}>
                        Check the date it was recovered. {recoveryProblem(item.recoveredOn)}
                      </span>
                    )}
                  </span>
                  {asksAttached && (
                    <ChoiceField
                      label={`Was it attached to the car? (${names.get(item.ref) ?? itemLabel(item)})`}
                      options={yesNo}
                      value={yesNoId(item.attached)}
                      onChange={(value) =>
                        onChange({
                          ...answers,
                          items: answers.items.map((i) =>
                            i.ref === item.ref ? { ...i, attached: value === 'yes' } : i,
                          ),
                        })
                      }
                    />
                  )}
                  <Button
                    variant="quiet"
                    onPress={() => {
                      onChange(withItems(crime, answers, takeItemOff(listed, item.ref)));
                      setSaid(`${names.get(item.ref) ?? itemLabel(item)} taken off.`);
                      // The fields stand open again once the last damaged or found item is off.
                      focusWhenPresent(() =>
                        document.getElementById(typing || (opensFirst && listed.length === 1) ? kindId : addItemId),
                      );
                    }}
                  >
                    Take off<span className="sr-only"> {names.get(item.ref) ?? itemLabel(item)}</span>
                  </Button>
                </li>
              ))}
            </ul>
          )}
          {typing ? (
            <fieldset className={own.newPerson}>
              <legend>{listed.length > 0 ? 'Another item' : labels.title}</legend>
              {typingHeld && (
                <p id={itemHoldId} tabIndex={-1} className={own.entryError}>
                  Nothing is saved yet: this item is not on the report. Add it, or press “Don’t add this item”, and save
                  again.
                </p>
              )}
              <div className={own.newPersonFields}>
                <SelectField
                  id={kindId}
                  label={labels.kind}
                  description={
                    isMotorVehicle(kind)
                      ? 'Its plate and VIN go on the vehicle’s own record, under Vehicles after the first save.'
                      : damaged
                        ? 'A car, a home or a shop is on the list too.'
                        : crime === 'Burglary'
                          ? 'A vehicle taken in the burglary is one of its items.'
                          : found
                            ? asksValue
                              ? 'A wallet and the money in it are two items. A car or a motorcycle is added after the first save.'
                              : 'Never type its number. Money found with it is another item.'
                            : fraud
                              ? asksValue
                                ? 'Money, a card, an identity, goods or anything else. Never type an account or card number.'
                                : 'List the money or goods got with it as another item. Never type its number.'
                              : 'A stolen vehicle, a motorcycle say, is added after the first save.'
                  }
                  options={descriptions.map((d) => ({ id: d.value, label: d.label }))}
                  selectedKey={typing.descriptionCode || null}
                  placeholder="Choose"
                  onSelectionChange={(code) => {
                    setStays(
                      (['serialNumber', 'make', 'model', 'color', 'value'] as const).filter((f) => typing[f] !== ''),
                    );
                    set('descriptionCode')(code);
                  }}
                  {...errorOf('descriptionCode')}
                />
                {asksOf('make') && (
                  <TextField
                    label="Make"
                    value={typing.make}
                    onChange={set('make')}
                    onKeyDown={onKey}
                    maxLength={propertyLimits.make}
                  />
                )}
                {asksOf('model') && (
                  <TextField
                    label="Model"
                    value={typing.model}
                    onChange={set('model')}
                    onKeyDown={onKey}
                    maxLength={propertyLimits.model}
                  />
                )}
                {asksOf('color') && (
                  <TextField
                    label="Color"
                    value={typing.color}
                    onChange={set('color')}
                    onKeyDown={onKey}
                    maxLength={propertyLimits.color}
                  />
                )}
                {asksValue && (
                  <TextField
                    id={valueId}
                    label={labels.value}
                    description="Leave blank if not known."
                    value={typing.value}
                    onChange={set('value')}
                    onKeyDown={onKey}
                    inputMode="numeric"
                    maxLength={12}
                    {...errorOf('value')}
                  />
                )}
                {asksSerial && (
                  <TextField
                    id={serialId}
                    label="Serial number"
                    description="As marked on it. Leave blank if not known."
                    value={typing.serialNumber}
                    onChange={set('serialNumber')}
                    onKeyDown={onKey}
                    maxLength={propertyLimits.serialAsMarked}
                    autoComplete="off"
                    autoCapitalize="characters"
                    spellCheck={false}
                    mono
                    {...errorOf('serialNumber')}
                  />
                )}
              </div>
              {asksAttached && (
                <ChoiceField
                  label="Was it attached to the car?"
                  description="A catalytic converter, a license plate, wheels or tires: Yes."
                  options={yesNo}
                  value={yesNoId(attached)}
                  onChange={(value) => onTyping({ ...typing, attached: value === 'yes' })}
                />
              )}
              {recovery && (
                <CheckboxField
                  label="It has been recovered"
                  isSelected={typing.recovered === true}
                  onChange={(recovered) => {
                    if (wrong?.field === 'recoveredOn') setWrong(undefined);
                    onTyping({ ...typing, recovered });
                  }}
                />
              )}
              {recovery && typing.recovered && (
                <div className={own.newPersonFields}>
                  <TextField
                    id={recoveredId}
                    label="Date recovered"
                    type="date"
                    isRequired
                    value={typing.recoveredOn ?? ''}
                    onChange={set('recoveredOn')}
                    onKeyDown={onKey}
                    {...errorOf('recoveredOn')}
                  />
                </div>
              )}
              <div className={own.newPersonActions}>
                <Button onPress={add}>Add the item</Button>
                {typedNow && (
                  <Button
                    variant="quiet"
                    onPress={() => {
                      onTyping(undefined);
                      setWrong(undefined);
                      focusWhenPresent(() =>
                        document.getElementById(opensFirst && listed.length === 0 ? kindId : addItemId),
                      );
                    }}
                  >
                    Don’t add this item
                  </Button>
                )}
              </div>
            </fieldset>
          ) : (
            <Button
              id={addItemId}
              onPress={() => {
                onTyping(emptyItem);
                focusWhenPresent(() => document.getElementById(kindId));
              }}
            >
              {listed.length === 0 ? 'Add an item' : 'Another item'}
            </Button>
          )}
        </>
      )}
    </div>
  );
}

const words = (list: NibrsCodeList | undefined, code: string | null | undefined) =>
  code ? `${list?.codes.find((c) => c.code === code)?.meaning ?? 'Code'} (${code})` : undefined;
const options = (list: NibrsCodeList | undefined, without: readonly string[] = []) =>
  (list?.codes ?? [])
    .filter((c) => !without.includes(c.code))
    .map((c) => ({ id: c.code, label: `${c.meaning} (${c.code})` }));

const nobodyWithoutRole = 'Nobody yet: people are added once the report is saved.';

export const biasQuestionId = (offenseCode: string) => `entry-bias-${offenseCode}`;
export const biasKindId = (offenseCode: string) => `${biasQuestionId(offenseCode)}-kind`;

/** The question that says which offense it is, on each page that asks one. */
const kindQuestions: Partial<Record<Crime, { id: string; asks: string }>> = {
  Theft: { id: kindOfTheftId, asks: 'What kind of theft?' },
  Assault: { id: whatTheyDidId, asks: 'What did they do?' },
  Fraud: { id: kindOfFraudId, asks: 'What kind of fraud?' },
  StolenVehicle: { id: ownMotorId, asks: ownMotorQuestion },
  DrugsOrWeapon: { id: foundTitleId, asks: 'What was found' },
};

/** The question that holds the save, by the field that asks it: after a bias "Yes" that is the kind of bias. */
export const openQuestionId = (question: OpenQuestion, crime: Crime, answers: CrimeAnswers) => {
  switch (question.ask) {
    case 'familyViolence':
      return familyViolenceQuestionId;
    case 'kind':
      return kindQuestions[crime]?.id ?? kindOfTheftId;
    case 'permission':
      return permissionId;
    case 'force':
      return forceId;
    case 'premises':
      return premisesId;
    case 'activity':
      return activityId(question.offenseCode);
    case 'victimType':
      return victimTypeId(question.personRef);
    case 'bias':
      return answers.bias[biasKey(crime, question.offenseCode)]?.answer === 'yes'
        ? biasKindId(question.offenseCode)
        : biasQuestionId(question.offenseCode);
  }
};
const victimTypeId = (personRef: string) => `entry-victim-type-${personRef}`;

export interface StateBlockProps {
  crime: Crime;
  answers: CrimeAnswers;
  onChange: (answers: CrimeAnswers) => void;
  state: StateAnswers;
  ctx: FillContext;
  lists: NibrsCodeLists | undefined;
  /** What the pattern is called in a sentence, for a charge that is not of it (E3). */
  patternName: string | undefined;
  /** The people in a victim's role, as the page names them, by key. */
  victimLabels: ReadonlyMap<string, string>;
  /** The questions that hold "Save and submit", once it was pressed. */
  held: readonly OpenQuestion[];
  /** The button that records the check: "Save and submit", or "Save and open" where the agency reviews no reports (E14). */
  checkedBy: string;
  /** Whether this person may put people on a report: without it Who has none, and none can be given a role there. */
  addsPeople: boolean;
  /** Whether a business has the role Suspect: it is no offender for the state report, which the block then says. */
  suspectsNoPerson?: boolean;
  /** Whether this user's roles let the page list items: vandalism's "attempted or completed" rests on what was damaged. */
  listsItems: boolean;
}

/** "For the state report": what was filled in, what the officer chose, and what is always asked. */
export function StateBlock({
  crime,
  answers,
  onChange,
  state,
  ctx,
  lists,
  patternName,
  victimLabels,
  held,
  checkedBy,
  addsPeople,
  suspectsNoPerson = false,
  listsItems,
}: StateBlockProps) {
  const [open, setOpen] = useState<keyof OwnAnswers>();
  const offenseCodes = state.offenses.map((o) => o.offenseCode);
  const first = state.offenses[0];
  const isFilled = (answer: string) => state.filled.some((f) => f.answer === answer);
  const setOwn = (changed: OwnAnswers) => onChange({ ...answers, own: { ...answers.own, ...changed } });
  /** As the request lists it: filled in, or the officer's own, for a line they can change. */
  const mark = (answer: string, key?: keyof OwnAnswers, usual = false) =>
    isFilled(answer) ? (
      <span className={own.filled}>{usual ? 'usual answer, check it' : 'filled in, check it'}</span>
    ) : key ? (
      <span className={own.quiet}>your answer</span>
    ) : null;
  const change = (key: keyof OwnAnswers, what: string) => (
    <Button variant="quiet" onPress={() => setOpen(open === key ? undefined : key)} aria-expanded={open === key}>
      Change<span className="sr-only"> {what}</span>
    </Button>
  );
  const offenseName = (code: string) => lists?.offenses.find((o) => o.code === code)?.name ?? 'Offense';
  const using = first?.details?.offenderSuspectedOfUsing ?? [];
  // Filled in only where nobody was seen, no phone or computer was the means and no drugs were used, and there the boxes open with "Change". Opening them answers nothing: the
  // answer is the officer's own from the first box they tick or untick. Until "Do we know who did it?" is answered,
  // nothing is asked of somebody who may not have been seen at all.
  const usingFilled = isFilled('8');
  const usingShown =
    open === 'suspectedOfUsing' ||
    answers.whoDidIt === 'known' ||
    answers.whoDidIt === 'seen' ||
    'suspectedOfUsing' in answers.own ||
    (answers.whoDidIt === 'nobody' && !usingFilled);
  const setUsing = (code: string, on: boolean) => {
    // From the boxes as they are shown, whichever answer that is.
    const now = using;
    // "Not applicable" stands alone; any other answer takes it off.
    const next = on
      ? code === codes.notUsing
        ? [code]
        : [...now.filter((c) => c !== codes.notUsing), code]
      : now.filter((c) => c !== code);
    if (next.length > 0 || answers.whoDidIt === 'nobody') return setOwn({ suspectedOfUsing: next });
    // Every box taken off again where the question is asked: not answered, so nothing of it stands in a later fill's way.
    const others = { ...answers.own };
    delete others.suspectedOfUsing;
    onChange({ ...answers, own: others });
  };
  const setBias = (code: string, bias: BiasAnswer) =>
    onChange({ ...answers, bias: { ...answers.bias, [biasKey(crime, code)]: bias } });
  const why = whyNoOffense(crime, answers, ctx);
  const kindQuestion = kindQuestions[crime]?.asks;
  const vehicle = crime === 'StolenVehicle' ? vehicleClass(answers) : undefined;

  return (
    <div className={own.state}>
      <p className={own.quiet}>
        Filled in from what you entered above, for you to check. “{checkedBy}” records that you checked them.
      </p>
      <dl className={own.stateList}>
        {offenseCodes.map((code) => (
          <div key={code}>
            <dt>Offense</dt>
            <Dd>
              <strong>
                {offenseName(code)} ({code})
              </strong>{' '}
              {mark('offense')}
              <span className={own.quiet}>
                {crime === 'DrugsOrWeapon'
                  ? ' Follows “What was found”.'
                  : crime === 'VehicleBurglary'
                    ? ' Follows “Was it attached to the car?”.'
                    : crime === 'StolenVehicle' && answers.vehicleKind !== 'Other' && code !== vehicleTheft
                      ? ' Follows “Kind of vehicle”: the state report counts one of this kind as a theft, and no motor vehicle.'
                      : ctx.typeKind ||
                          crime === 'Burglary' ||
                          crime === 'Vandalism' ||
                          (crime === 'StolenVehicle' && answers.vehicleKind !== 'Other')
                        ? ' Follows from the type.'
                        : ` Follows “${kindQuestion}”.`}
              </span>
            </Dd>
          </div>
        ))}
        {first && robberyBeside(crime, answers) && (
          <div>
            <dt>Robbery (120)</dt>
            <Dd standIn>
              <strong>Not filled in.</strong> {robberyBesideText}
            </Dd>
          </div>
        )}
        {!first && (
          <div>
            <dt>Offense</dt>
            <Dd standIn>
              {why === 'kind' ? (
                <span className={own.quiet}>
                  {crime === 'DrugsOrWeapon'
                    ? listsItems
                      ? 'List what was found, above: each kind is an offense of its own.'
                      : 'Your roles don’t let you list what was found. Choose the offense in the report’s NIBRS part once it is saved.'
                    : `Answer “${kindQuestion}” above.`}
                </span>
              ) : (
                <>
                  <strong>None filled in.</strong>{' '}
                  {why === 'force'
                    ? robberyText
                    : why === 'permission'
                      ? permissionText
                      : `The charge on this report is not ${patternName ?? 'a crime of this kind'} for the state report. Choose the offense in the report’s NIBRS part once it is saved.`}
                </>
              )}
              {crime !== 'Assault' &&
                why !== 'kind' &&
                (answersAboutOffense(answers) ||
                  (crime === 'Burglary' && holdsBurglary(answers)) ||
                  (crime === 'DrugsOrWeapon' && holdsFound(answers))) && (
                  <span className={own.stateLine}>
                    What you answered about the offense ({crime === 'Burglary' && 'how they got in, '}
                    {crime === 'DrugsOrWeapon' && 'what they were doing with it, '}the kind of place, bias and the rest)
                    is not saved while it is so. It is back when{' '}
                    {why === 'force' || why === 'permission' ? 'that answer changes' : 'the charge is taken off'}.
                  </span>
                )}
              {/* An assault's answers about a victim go with the offense too, also before anybody has said what was done. */}
              {crime === 'Assault' &&
                (answersAboutOffense(answers) || holdsAssault({ ...answers, whatTheyDid: '' })) && (
                  <span className={own.stateLine}>
                    What you answered about the offense (how the victim knows the suspect, the injuries, the weapon and
                    the rest) is not saved while it is so. It is saved once{' '}
                    {why === 'kind' ? 'that question is answered' : 'the charge is taken off'}.
                  </span>
                )}
            </Dd>
          </div>
        )}
        {first && (
          <>
            <div>
              <dt>Attempted or completed</dt>
              <Dd>
                {first?.details?.attemptedCompleted ? (
                  <>
                    <strong>{words(lists?.attemptedCompleted, first.details.attemptedCompleted)}</strong>{' '}
                    {crime === 'Assault' ? (
                      <>
                        {mark('7')}
                        <span className={own.quiet}> Every assault is completed for the state report.</span>
                      </>
                    ) : (
                      <>
                        {mark('7', 'attempted')} {change('attempted', 'attempted or completed')}
                      </>
                    )}
                  </>
                ) : (
                  crime !== 'Assault' && (
                    <>
                      <span className={own.quiet}>
                        {crime === 'Vandalism' && !listsItems
                          ? 'Your roles don’t let you list what was damaged.'
                          : outcomeAskedBy[crime]}
                      </span>
                      {/* No question of this page says that somebody tried and damaged nothing. */}
                      {crime === 'Vandalism' && <> {change('attempted', 'attempted or completed')}</>}
                    </>
                  )
                )}
                {crime !== 'Assault' && open === 'attempted' && (
                  <SelectField
                    label="Attempted or completed"
                    options={options(lists?.attemptedCompleted)}
                    selectedKey={first?.details?.attemptedCompleted ?? null}
                    onSelectionChange={(code) => setOwn({ attempted: code })}
                  />
                )}
              </Dd>
            </div>
            {crime === 'Burglary' && (
              <div>
                <dt>Method of entry</dt>
                <Dd>
                  {first.details.methodOfEntry ? (
                    <>
                      <strong>{words(lists?.methodOfEntry, first.details.methodOfEntry)}</strong> {mark('11')}
                    </>
                  ) : (
                    <span className={own.quiet}>
                      Answer “
                      {answers.gotIn === ''
                        ? 'Did they get in?'
                        : answers.gotIn === 'yes'
                          ? 'How did they get in?'
                          : 'Did they use force?'}
                      ” above.
                    </span>
                  )}
                </Dd>
              </div>
            )}
            {crime === 'StolenVehicle' && answers.tookVehicle === 'yes' && (
              <div>
                <dt>Property</dt>
                <Dd standIn={!(vehicle && hasVehicle(answers))}>
                  {vehicle && hasVehicle(answers) ? (
                    <>
                      <strong>
                        The vehicle, stolen ({stolenLoss}){isFound(answers) && ` and recovered (${recoveredLoss})`}
                      </strong>{' '}
                      <span className={own.quiet}>
                        {vehicle.offense === vehicleTheft
                          ? 'Counted as one stolen vehicle, once.'
                          : 'As property of its own kind, and not counted among stolen vehicles.'}
                      </span>
                    </>
                  ) : (
                    <span className={own.quiet}>
                      {hasVehicle(answers)
                        ? 'Choose what kind of vehicle it is, above.'
                        : 'No vehicle yet: look it up or enter it above.'}
                    </span>
                  )}
                </Dd>
              </div>
            )}
            {nobodyGotAnything(crime, answers) && (
              <div>
                <dt>Property</dt>
                {isFilled('14') ? (
                  <Dd>
                    <strong>Nothing taken: None ({codes.lossNone})</strong> {mark('14')}
                    <span className={own.quiet}>
                      {' '}
                      Follows “
                      {crime === 'StolenVehicle'
                        ? 'Did they take the vehicle?'
                        : crime === 'Burglary' && answers.gotIn === 'no'
                          ? 'Did they get in?'
                          : asksTaken(crime) && takenQuestion[crime]}
                      ”.
                    </span>
                  </Dd>
                ) : (
                  <Dd standIn>
                    <span className={own.quiet}>
                      Not filled in: “None” goes with an attempted {crime === 'Fraud' ? 'fraud' : 'theft'} only, and you
                      answered otherwise above.
                    </span>
                  </Dd>
                )}
              </div>
            )}
            <div>
              <dt>Kind of place</dt>
              <Dd>
                {first?.details?.locationType ? (
                  <>
                    <strong>{words(lists?.locationType, first.details.locationType)}</strong>{' '}
                    {mark('9', 'locationType')} {change('locationType', 'the kind of place')}
                  </>
                ) : (
                  <span className={own.quiet}>Answer “Kind of place” above.</span>
                )}
                {open === 'locationType' && (
                  <SelectField
                    label="Location type"
                    options={options(
                      lists?.locationType,
                      takesPlace(codes.cyberspace, offenseCodes) ? [] : [codes.cyberspace],
                    )}
                    selectedKey={first?.details?.locationType ?? null}
                    onSelectionChange={(code) => setOwn({ locationType: code })}
                  />
                )}
              </Dd>
            </div>
            {crime === 'DrugsOrWeapon' && <FoundLines state={state} lists={lists} isFilled={isFilled} />}
            {asksPremises(crime, answers, ctx) && (
              <div>
                <dt>Rooms or units entered</dt>
                <Dd>
                  {first.details.premisesEntered ? (
                    <>
                      <strong>{first.details.premisesEntered}</strong> <span className={own.quiet}>your answer</span>
                    </>
                  ) : (
                    <span className={own.quiet}>Answer how many, under the kind of place above.</span>
                  )}
                </Dd>
              </div>
            )}
            <div>
              <dt>Victim</dt>
              <Dd>
                {crime === 'DrugsOrWeapon' ? (
                  <>
                    <strong>{words(lists?.victimType, codes.society)}</strong> {mark('25')}
                    <span className={own.quiet}>
                      {' '}
                      Every offense here is against society, so nobody on the page is its victim.
                      {ctx.victimRefs.length > 0 &&
                        ' The role Victim under Who stays on the report, and is not in this answer.'}
                    </span>
                  </>
                ) : ctx.victimRefs.length === 0 ? (
                  <span className={own.quiet}>
                    {addsPeople ? 'Nobody yet: give the victim the role Victim under Who.' : nobodyWithoutRole}
                  </span>
                ) : (
                  ctx.victimRefs.map((ref) => {
                    const name = victimLabels.get(ref) ?? 'A person';
                    if (crime === 'Assault' && ctx.organizationRefs?.includes(ref))
                      return (
                        <span key={ref} className={own.stateLine}>
                          <strong>{name}</strong>:{' '}
                          <span className={own.quiet}>left out, since only a person is the victim of an assault.</span>
                        </span>
                      );
                    if (!ctx.organizationRefs?.includes(ref))
                      return (
                        <span key={ref} className={own.stateLine}>
                          <strong>{name}</strong>: an individual ({codes.individual}), victim of{' '}
                          {offenseCodes.join(' and ')} {mark('25')}
                        </span>
                      );
                    const isHeld = held.some((q) => q.ask === 'victimType' && q.personRef === ref);
                    return (
                      <ChoiceField
                        key={ref}
                        id={victimTypeId(ref)}
                        label={`What kind of victim is ${name}?`}
                        options={options(lists?.victimType).filter((o) =>
                          lists?.rules.organizationVictimTypes.includes(o.id),
                        )}
                        value={answers.victimTypes[ref] ?? ''}
                        onChange={(type) =>
                          onChange({ ...answers, victimTypes: { ...answers.victimTypes, [ref]: type } })
                        }
                        description={answers.victimTypes[ref] ? `Victim of ${offenseCodes.join(' and ')}.` : undefined}
                        error={isHeld && !answers.victimTypes[ref] ? askedText : undefined}
                      />
                    );
                  })
                )}
                {crime === 'Assault' && ctx.victimRefs.length > 0 && (
                  <span className={`${own.quiet} ${own.stateLine}`}>
                    An officer assaulted on duty is a kind of victim of its own: choose it in the report’s NIBRS part
                    once it is saved.
                  </span>
                )}
              </Dd>
            </div>
          </>
        )}
        {crime === 'Assault' && first && (
          <AssaultLines
            state={state}
            lists={lists}
            victimLabels={victimLabels}
            notAsked={notAskedOf(answers, offenseCodes, ctx.victimRefs)}
            isFilled={(answer, ref) => state.filled.some((f) => f.answer === answer && f.ref === ref)}
          />
        )}
        <div>
          <dt>Offender</dt>
          <Dd>
            {state.unknownOffender ? (
              <>
                <strong>Unknown: nobody saw anyone (00)</strong> {mark('36')}
                {ctx.suspectRefs.length > 0 && (
                  <span className={`${own.stateLine} ${own.entryError}`}>
                    {ctx.suspectRefs.length === 1 ? 'A person' : `${ctx.suspectRefs.length} people`} under Who{' '}
                    {ctx.suspectRefs.length === 1 ? 'has' : 'have'} the role Suspect, and nobody saw anyone. The state
                    report leaves them out: change one of the two answers.
                  </span>
                )}
              </>
            ) : state.offenders.length > 0 ? (
              <strong>
                {state.offenders.length === 1
                  ? 'The suspect under Who'
                  : `The ${state.offenders.length} suspects under Who`}
              </strong>
            ) : (
              <span className={own.quiet}>
                {answers.whoDidIt === ''
                  ? `Answer “${whoLabels(crime).asks}” above.`
                  : !addsPeople
                    ? nobodyWithoutRole
                    : suspectsNoPerson
                      ? 'Nobody yet: only a person is an offender for the state report. Under Who, a business has the role Suspect.'
                      : 'Nobody yet: give them the role Suspect under Who.'}
              </span>
            )}
          </Dd>
        </div>
        {usingFilled && (
          <div>
            <dt>Alcohol, drugs or a computer</dt>
            <Dd>
              <strong>Not suspected of using any ({codes.notUsing})</strong> {mark('8', undefined, true)}{' '}
              <Button
                variant="quiet"
                aria-expanded={open === 'suspectedOfUsing'}
                onPress={() => {
                  const opens = open !== 'suspectedOfUsing';
                  setOpen(opens ? 'suspectedOfUsing' : undefined);
                  if (opens) focusWhenPresent(() => document.getElementById(usingId));
                }}
              >
                Change<span className="sr-only"> suspected of using</span>
              </Button>
            </Dd>
          </div>
        )}
        {cargoAsked(offenseCodes, ctx) && (
          <div>
            <dt>Cargo theft</dt>
            <Dd>
              {state.cargoTheft === null ? (
                <StandIn>Not answered</StandIn>
              ) : (
                <strong>{state.cargoTheft ? 'A cargo theft (Y)' : 'Not a cargo theft (N)'}</strong>
              )}{' '}
              {mark('2A', 'cargoTheft', true)} {change('cargoTheft', 'cargo theft')}
              {open === 'cargoTheft' && (
                <ChoiceField
                  label="Was it cargo: goods being moved in commerce?"
                  options={yesNo}
                  value={state.cargoTheft === null ? '' : yesNoId(state.cargoTheft)}
                  onChange={(value) => setOwn({ cargoTheft: value === 'yes' })}
                />
              )}
            </Dd>
          </div>
        )}
      </dl>

      {first && usingShown && (
        <fieldset id={usingId} tabIndex={-1} className={own.described}>
          <legend>Had they been drinking or using drugs? Was a phone or computer used to do it?</legend>
          {(lists?.offenderSuspectedOfUsing.codes ?? []).map((c) => (
            <CheckboxField
              key={c.code}
              label={`${c.meaning} (${c.code})`}
              isSelected={using.includes(c.code)}
              onChange={(on) => setUsing(c.code, on)}
            />
          ))}
        </fieldset>
      )}
      {biasAskedOf(crime, offenseCodes).map((code) => {
        const bias = answers.bias[biasKey(crime, code)] ?? noBiasAnswer;
        const isHeld = held.some((q) => q.ask === 'bias' && q.offenseCode === code);
        return (
          <div key={code} className={own.described}>
            <ChoiceField
              id={biasQuestionId(code)}
              label={
                crime === 'DrugsOrWeapon'
                  ? 'Any sign that this was done out of bias?'
                  : offenseCodes.length === 1
                    ? 'Any sign the victim was chosen out of bias?'
                    : `Any sign the victim was chosen out of bias? (${offenseName(code)})`
              }
              options={[
                { id: 'no', label: 'No' },
                { id: 'yes', label: 'Yes' },
                { id: 'unknown', label: 'Not known' },
              ]}
              value={bias.answer}
              onChange={(value) =>
                setBias(code, { answer: value as BiasAnswer['answer'], kinds: value === 'yes' ? bias.kinds : [] })
              }
              error={isHeld && bias.answer === '' ? askedText : undefined}
            />
            {bias.answer === 'yes' && (
              <SelectField
                id={biasKindId(code)}
                label="What kind of bias?"
                description={
                  bias.kinds.length === 0 ? 'Until you choose one, a draft is saved without your Yes.' : undefined
                }
                options={options(lists?.biasMotivation, [codes.biasNone, codes.biasUnknown])}
                selectedKey={bias.kinds[0] ?? null}
                placeholder="Choose"
                onSelectionChange={(kind) => setBias(code, { answer: 'yes', kinds: [kind] })}
                error={isHeld && bias.kinds.length === 0 ? 'Choose the kind of bias.' : undefined}
              />
            )}
          </div>
        );
      })}
    </div>
  );
}

/** What was found, for the state report: the weapon of 520, and what they were doing with it, for each offense. */
function FoundLines({
  state,
  lists,
  isFilled,
}: Pick<StateBlockProps, 'state' | 'lists'> & { isFilled: (answer: string) => boolean }) {
  const said = (list: NibrsCodeList | undefined, codes: readonly string[]) =>
    codes.map((code) => words(list, code)).join(', ');
  const weapons = state.offenses.flatMap((o) => (o.details.weapons ?? []).map((w) => w.code));
  return (
    <>
      <div>
        <dt>What they were doing</dt>
        <Dd>
          {state.offenses.map((o) => {
            const activities = o.details.criminalActivities ?? [];
            return (
              <span key={o.ref} className={own.stateLine}>
                {state.offenses.length > 1 && <span className={own.quiet}>{o.offenseCode}: </span>}
                {activities.length > 0 ? (
                  <>
                    <strong>{said(lists?.criminalActivity, activities)}</strong>{' '}
                    <span className={own.quiet}>your answer</span>
                  </>
                ) : (
                  <span className={own.quiet}>Answer what they were doing with it, above.</span>
                )}
              </span>
            );
          })}
        </Dd>
      </div>
      {weapons.length > 0 && (
        <div>
          <dt>Weapon</dt>
          <Dd>
            <strong>{said(lists?.weaponForce, weapons)}</strong>{' '}
            {isFilled('13') && <span className={own.filled}>filled in, check it</span>}
          </Dd>
        </div>
      )}
    </>
  );
}

type Victim = StateAnswers['victims'][number];

/** What an assault's own answers are for the state report: the weapon or force, and each victim's injury and relationships. */
function AssaultLines({
  state,
  lists,
  victimLabels,
  notAsked,
  isFilled,
}: Pick<StateBlockProps, 'state' | 'lists' | 'victimLabels'> & {
  /** What was answered that this assault does not ask (`notAskedOf`). */
  notAsked: readonly string[];
  isFilled: (answer: string, ref: string | null | undefined) => boolean;
}) {
  const offenseCodes = state.offenses.map((o) => o.offenseCode);
  const mark = (answer: string, ref: string | null | undefined) =>
    isFilled(answer, ref) ? (
      <span className={own.filled}>filled in, check it</span>
    ) : (
      <span className={own.quiet}>your answer</span>
    );
  const said = (list: NibrsCodeList | undefined, codes: readonly string[]) =>
    codes.map((code) => words(list, code)).join(', ');
  /** The suspects in the order of the page, which is the number the save gives each. */
  const numberOf = (ref: string | null | undefined) => state.offenders.findIndex((o) => o.ref === ref) + 1;
  const others = (v: Victim) => state.offenders.filter((o) => o.personRef !== v.personRef);
  /** One line for each victim, by name where there are several. */
  const each = (
    what: string,
    answer: string,
    codesOf: (v: Victim) => string,
    asks: (v: Victim) => string,
    left: (v: Victim) => string = () => '',
  ) => (
    <div>
      <dt>{what}</dt>
      <Dd>
        {state.victims.map((v) => {
          const text = codesOf(v);
          const name = victimLabels.get(v.personRef ?? '') ?? 'A person';
          return (
            <span key={v.ref} className={own.stateLine}>
              {state.victims.length > 1 && <span className={own.quiet}>{name}: </span>}
              {text ? (
                <>
                  <strong>{text}</strong> {mark(answer, v.ref)}
                  {left(v) && <span className={own.quiet}> {left(v)}</span>}
                </>
              ) : (
                <span className={own.quiet}>{asks(v)}</span>
              )}
            </span>
          );
        })}
      </Dd>
    </div>
  );
  return (
    <>
      {asksWeaponAndInjury(offenseCodes) && (
        <>
          {state.offenses.map((o) => (
            <div key={o.ref}>
              <dt>Weapon or force</dt>
              <Dd>
                {(o.details.weapons ?? []).length > 0 ? (
                  <>
                    <strong>
                      {said(
                        lists?.weaponForce,
                        (o.details.weapons ?? []).map((w) => w.code),
                      )}
                    </strong>{' '}
                    {mark('13', o.ref)}
                  </>
                ) : (
                  <span className={own.quiet}>Answer “Was a weapon or force used?” above.</span>
                )}
              </Dd>
            </div>
          ))}
          {state.victims.length > 0 &&
            each(
              'Injury',
              '33',
              (v) => said(lists?.injury, v.details?.injuries ?? []),
              () => 'Answer whether they were hurt, above.',
            )}
        </>
      )}
      {asksCircumstances(offenseCodes) &&
        state.victims.length > 0 &&
        each(
          'Circumstances',
          '31',
          (v) => said(lists?.circumstances, v.details?.circumstances ?? []),
          () => 'Answer “What led to it?” above.',
        )}
      {state.victims.length > 0 &&
        state.offenders.length > 0 &&
        each(
          'Relationship',
          '35',
          (v) =>
            (v.relationships ?? [])
              .map((r) => {
                const which = state.offenders.length > 1 ? `, to suspect ${numberOf(r.offenderRef)}` : '';
                return `${words(lists?.relationship, r.code)}${which}`;
              })
              .join('; '),
          (v) =>
            others(v).length === 0
              ? 'They are both victim and suspect: say so in the report’s NIBRS part once it is saved.'
              : 'Answer how the victim knows them, under Who.',
          (v) => {
            const open = others(v).filter((o) => !(v.relationships ?? []).some((r) => r.offenderRef === o.ref));
            return open.length === 0
              ? ''
              : `Not answered yet for ${open.map((o) => `suspect ${numberOf(o.ref)}`).join(' and ')}.`;
          },
        )}
      {notAsked.length > 0 && (
        <div>
          <dt>Not saved</dt>
          <Dd standIn>
            <span className={own.quiet}>
              Your answers about {listedWords(notAsked)}: the state report does not ask them of this offense. They are
              kept on this page.
            </span>
          </Dd>
        </div>
      )}
    </>
  );
}
