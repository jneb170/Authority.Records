// The questions of the family violence section (Documents/specs/family-violence.md), apart from how they are saved: the saved
// report's own form (FamilyViolenceSection.tsx) and the entry page of a report that is not saved yet (entry/, roadmap 4.13)
// ask the same ones. What each answer opens, and which question the agency's state asks, is decided here once.
import type { AgencySettings } from '../../api/agency';
import { ChoiceField, yesNo } from '../../components/ChoiceField';
import { DateTimeField } from '../../components/DateTimeField';
import { CheckboxField, SelectField } from '../../components/fields';
import { fieldId } from '../../components/form';
import { asksWhich, happenedTwice, whichTimeOptions, type WhichTime } from '../../time/enteredTime';
import {
  asksStateLaw,
  isConcern,
  isInjury,
  lethalityChoices,
  personLabel,
  sectionLabels,
  victimKey,
  victimLabels,
  victimOf,
  whichKey,
  withAnswer,
  withListed,
  withVictim,
  type FamilyViolence,
  type SectionField,
  type TypedSection,
  type TypedTime,
  type TypedVictim,
} from './familyViolence';
import styles from './familyViolence.module.css';

const optionsOf = (choices: readonly { code: string; label: string }[]) =>
  choices.map((c) => ({ id: c.code, label: c.label }));
const notRecorded = { id: '', label: 'Not recorded' };

/** A sentence of help with the law it rests on, where the agency's state has one on file. */
const cited = (text: string, law: string | undefined) => (law ? `${text} ${law}.` : text);

interface FieldsProps {
  /** What the fields' ids are made of (`fieldId`), with the key of each: an error summary links to them. */
  formId: string;
  record: FamilyViolence;
  typed: TypedSection;
  /** By the field's key. */
  errors: Readonly<Record<string, string>>;
  /** An answer given: the section with it, and the keys of the fields it answers. */
  onChange: (next: (typed: TypedSection) => TypedSection, ...keys: string[]) => void;
  isReadOnly?: boolean;
}

/** "Is this family violence?": nothing else of the section is asked before it. */
export function FamilyViolenceAnswer({
  formId,
  record,
  typed,
  errors,
  onChange,
  isReadOnly = false,
  isRequired = false,
}: FieldsProps & { isRequired?: boolean }) {
  const { law } = record;
  return (
    <ChoiceField
      id={fieldId(formId, 'answer')}
      label={sectionLabels.answer}
      isRequired={isRequired}
      help={
        law
          ? cited(
              'Family, household and dating violence all count. The report is written whether or not anyone is arrested.',
              law.report,
            )
          : 'Family, household and dating violence all count.'
      }
      options={optionsOf(record.choices.answers)}
      value={typed.answer}
      onChange={(answer) => onChange((t) => withAnswer(record, t, answer), 'answer')}
      isReadOnly={isReadOnly}
      error={errors.answer}
    />
  );
}

/** The rest of the section, once that is answered: the victims with their notices, and what the call was. */
export function FamilyViolenceFields({
  formId,
  record,
  typed,
  errors,
  onChange,
  isReadOnly = false,
  names,
  settings,
  askTwice = [],
  peoplePart,
}: FieldsProps & {
  /** The names this reader may see, by the person's entry. */
  names: ReadonlyMap<string, string>;
  settings: Pick<AgencySettings, 'ambiguousLocalTime'>;
  /** Times the server asked "which one?" for, where this page had read that the agency does not ask. */
  askTwice?: readonly string[];
  /** What the screen calls the part where people are put on the report. */
  peoplePart: string;
}) {
  const zone = record.timeZoneId;
  const { law, people } = record;
  const concerns = isConcern(typed.answer);
  const set = <K extends SectionField & keyof TypedSection>(field: K, value: TypedSection[K]) =>
    onChange((t) => ({ ...t, [field]: value }), field, whichKey(field));
  const setVictim = <K extends keyof TypedVictim>(id: string, field: K, value: TypedVictim[K]) =>
    onChange((t) => withVictim(t, id, { [field]: value }), victimKey(id, field), whichKey(victimKey(id, field)));

  const timeField = (key: string, label: string, help: string, value: TypedTime, onChange: (t: TypedTime) => void) => (
    <div className={styles.time}>
      <DateTimeField
        id={fieldId(formId, key)}
        label={label}
        help={help}
        value={value.value}
        // The answer for a time that happened twice belongs to the time it was given for, never to another.
        onChange={(next) => onChange({ value: next })}
        timeZone={zone}
        error={errors[key]}
        isReadOnly={isReadOnly}
      />
      {(asksWhich(settings) || askTwice.includes(key)) && happenedTwice(value.value, zone) && (
        <SelectField
          id={fieldId(formId, whichKey(key))}
          label={`${label}: this time happened twice. Which one?`}
          isRequired
          placeholder="Choose"
          options={whichTimeOptions}
          selectedKey={value.which ?? ''}
          onSelectionChange={(which) => onChange({ ...value, which: which as WhichTime })}
          error={errors[whichKey(key)]}
          isDisabled={isReadOnly}
        />
      )}
    </div>
  );
  const question = (
    field: 'childrenPresent' | 'deadlyWeapon' | 'fosterHome' | 'suspectMilitary',
    help?: string | null,
  ) => (
    <ChoiceField
      id={fieldId(formId, field)}
      label={sectionLabels[field]}
      help={help ?? undefined}
      options={yesNo}
      value={typed[field]}
      onChange={(value) => set(field, value)}
      isReadOnly={isReadOnly}
      error={errors[field]}
    />
  );

  const victimFields = (id: string, label: string) => {
    const v = victimOf(typed, id);
    const key = (field: keyof typeof victimLabels) => victimKey(id, field);
    return (
      <div role="group" aria-label={label} className={`${styles.stack} ${styles.victimFields}`}>
        <div className={styles.fields}>
          <ChoiceField
            id={fieldId(formId, key('notice'))}
            label={victimLabels.notice}
            help={
              law
                ? cited('Every adult victim gets the written notice, whatever you then find.', law.notice)
                : 'The written notice of a victim’s rights, where your agency gives one.'
            }
            options={yesNo}
            value={v.notice}
            onChange={(value) => setVictim(id, 'notice', value)}
            isReadOnly={isReadOnly}
          />
          {v.notice === 'yes' &&
            timeField(
              key('noticeGivenAt'),
              victimLabels.noticeGivenAt,
              'When this victim was handed the notice.',
              v.noticeGivenAt,
              (value) => setVictim(id, 'noticeGivenAt', value),
            )}
          {v.notice === 'no' && (
            <SelectField
              id={fieldId(formId, key('noticeNotGiven'))}
              label={victimLabels.noticeNotGiven}
              isRequired
              placeholder="Choose"
              options={optionsOf(record.choices.noticeReasons)}
              selectedKey={v.noticeNotGiven}
              onSelectionChange={(value) => setVictim(id, 'noticeNotGiven', value)}
              error={errors[key('noticeNotGiven')]}
              isDisabled={isReadOnly}
            />
          )}
        </div>
        {concerns && (
          <div className={styles.fields}>
            <SelectField
              id={fieldId(formId, key('injury'))}
              label={victimLabels.injury}
              help="What you saw, or were told."
              options={[notRecorded, ...optionsOf(record.choices.injuries)]}
              selectedKey={v.injury}
              onSelectionChange={(value) => setVictim(id, 'injury', value)}
              error={errors[key('injury')]}
              isDisabled={isReadOnly}
            />
            {isInjury(v.injury) && (
              <ChoiceField
                id={fieldId(formId, key('injuriesPhotographed'))}
                label={victimLabels.injuriesPhotographed}
                options={yesNo}
                value={v.injuriesPhotographed}
                onChange={(value) => setVictim(id, 'injuriesPhotographed', value)}
                isReadOnly={isReadOnly}
                error={errors[key('injuriesPhotographed')]}
              />
            )}
            <ChoiceField
              id={fieldId(formId, key('breathingImpeded'))}
              label={victimLabels.breathingImpeded}
              help={cited(
                'Pressure on the throat or neck, or the nose or mouth covered. Ask: there is often no mark.',
                law?.breathing,
              )}
              options={yesNo}
              value={v.breathingImpeded}
              onChange={(value) => setVictim(id, 'breathingImpeded', value)}
              isReadOnly={isReadOnly}
              error={errors[key('breathingImpeded')]}
            />
            {lethalityChoices(record, id).length > 0 && (
              <SelectField
                id={fieldId(formId, key('lethality'))}
                label={victimLabels.lethality}
                options={[notRecorded, ...optionsOf(lethalityChoices(record, id))]}
                selectedKey={v.lethality}
                onSelectionChange={(value) => setVictim(id, 'lethality', value)}
                error={errors[key('lethality')]}
                isDisabled={isReadOnly}
              />
            )}
          </div>
        )}
      </div>
    );
  };

  return (
    <>
      <div
        role="group"
        aria-labelledby={`${formId}-victims-title`}
        id={fieldId(formId, 'victims')}
        tabIndex={-1}
        className={styles.victims}
      >
        <h3 id={`${formId}-victims-title`} className={styles.subTitle}>
          {concerns ? 'Who are the victims?' : 'Was anyone given the written notice?'}
        </h3>
        <p className={styles.muted}>
          {concerns
            ? `List each one. A person who is not here is added to the report under ${peoplePart} first.`
            : 'List a person only to record their notice. One with no answer about it is not kept.'}
        </p>
        {errors.victims && <p className={styles.error}>{errors.victims}</p>}
        {people.length === 0 && (
          <p>Nobody on the report can be listed yet. A suspect or an arrestee is not listed as a victim.</p>
        )}
        {people.map((person) => {
          const label = personLabel(person, names);
          const id = person.involvementId;
          const listed = typed.listed.includes(id);
          return (
            <div key={id} className={styles.victim}>
              <CheckboxField
                id={fieldId(formId, victimKey(id, 'involvementId'))}
                label={label}
                isSelected={listed}
                onChange={(on) => onChange((t) => withListed(record, t, id, on), victimKey(id, 'involvementId'))}
                isDisabled={isReadOnly}
                {...(errors[victimKey(id, 'involvementId')]
                  ? { error: errors[victimKey(id, 'involvementId')] as string }
                  : {})}
              />
              {listed && victimFields(id, label)}
            </div>
          );
        })}
      </div>
      {concerns && (
        <div role="group" aria-label="The call" className={styles.fields}>
          {question('childrenPresent', 'Whether a child was there, or saw or heard it.')}
          {question(
            'deadlyWeapon',
            law && cited('It makes a magistrate’s order for emergency protection mandatory.', law.emergencyOrder),
          )}
          <ChoiceField
            id={fieldId(formId, 'earlierViolence')}
            label={sectionLabels.earlierViolence}
            help="What you were told or found. It does not mean a conviction."
            options={optionsOf(record.choices.earlierViolence)}
            value={typed.earlierViolence}
            onChange={(value) => set('earlierViolence', value)}
            isReadOnly={isReadOnly}
            error={errors.earlierViolence}
          />
          <SelectField
            id={fieldId(formId, 'orderRequestedBy')}
            label={sectionLabels.orderRequestedBy}
            help="Who asked the magistrate for it, after an arrest."
            options={[notRecorded, ...optionsOf(record.choices.orderRequesters)]}
            selectedKey={typed.orderRequestedBy}
            onSelectionChange={(value) => set('orderRequestedBy', value)}
            error={errors.orderRequestedBy}
            isDisabled={isReadOnly}
          />
        </div>
      )}
      {concerns && asksStateLaw(record) && (
        <div role="group" aria-label="Notices the law asks for" className={styles.fields}>
          {question('fosterHome', cited('Family and Protective Services has to be told.', law?.fosterHome))}
          {typed.fosterHome === 'yes' &&
            timeField(
              'fosterHomeReportedAt',
              sectionLabels.fosterHomeReportedAt,
              'When the department was told.',
              typed.fosterHomeReportedAt,
              (value) => set('fosterHomeReportedAt', value),
            )}
          {question(
            'suspectMilitary',
            cited(
              'On active duty, or in the state’s military forces. Their service is sent a written notice.',
              law?.military,
            ),
          )}
          {typed.suspectMilitary === 'yes' &&
            timeField(
              'militaryNoticeAt',
              sectionLabels.militaryNoticeAt,
              'When the notice was sent to the staff judge advocate or the provost marshal.',
              typed.militaryNoticeAt,
              (value) => set('militaryNoticeAt', value),
            )}
        </div>
      )}
    </>
  );
}
