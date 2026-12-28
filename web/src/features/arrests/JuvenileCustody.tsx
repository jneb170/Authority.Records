// A juvenile's own parts of the custody record (post-MVP item 6, Documents/specs/juvenile-custody.md): as recorded, and as the
// custody form asks for them (ArrestCustody.tsx). What is asked, the choices and the law come with the read, so no state's
// rule is here. The adults named are not on the report, so their names are shown here and nowhere else.
import type { ReactNode } from 'react';
import { ChoiceField, yesNo } from '../../components/ChoiceField';
import { fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { textWithheldHint } from '../../components/PseudonymNote';
import { ArrestPicklists, type ArrestCustodyRecord } from './api';
import {
  custodyLabels,
  custodyLimits,
  noJuvenileFacilities,
  noProcessingOffices,
  recordedTime,
  standing,
  standingKeys,
  victimWithheld,
  type FieldKey,
  type JuvenileKey,
  type TimeKey,
  type TypedCustody,
} from './custodyForm';
import { PicklistSelect } from './PicklistField';
import styles from './arrests.module.css';
import { Dd } from '../../components/Value';

/** The parts in the order they are asked, under the headings both the record and the form have. */
const groups = [
  { id: 'office', title: 'Processing office', keys: ['processingOfficeId', 'processingInAt', 'processingOutAt'] },
  { id: 'parent', title: 'Parent or guardian', keys: ['parentName', 'parentRelation', 'parentToldAt', 'parentNote'] },
  { id: 'court', title: 'Juvenile court', keys: ['courtOfficeToldAt', 'caseHandling', 'caseHandledAt'] },
  { id: 'statement', title: 'Statement', keys: ['statementWarnedAt', 'statementWarnedBy'] },
] as const satisfies readonly { id: string; title: string; keys: readonly JuvenileKey[] }[];

const noticeText = (law: string) =>
  `A parent or guardian, and the office the juvenile court names, are to be told promptly, with the reason (${law}).`;

/** Formats one recorded part for reading: null when it is not recorded. */
export type ReadPart = (key: JuvenileKey) => string | null;

/** A juvenile's parts as text: `item` names a picklist's item, `time` formats a time. */
export function readParts(
  record: ArrestCustodyRecord,
  item: (id: string | null) => string | null,
  time: (at: { at: string; zone: string } | null) => string | null,
): ReadPart {
  const juvenile = record.juvenile;
  return (key) => {
    if (!juvenile) return null;
    const choice = (choices: readonly { code: string; label: string }[], code: string | null) =>
      code && (choices.find((c) => c.code === code)?.label ?? code);
    switch (key) {
      case 'juvenileFacilityId':
        return item(juvenile.facilityId);
      case 'processingOfficeId':
        return item(juvenile.processingOfficeId);
      case 'releasedToRelation':
        return choice(juvenile.releaseRelations, juvenile.releasedToRelation);
      case 'parentRelation':
        return choice(juvenile.releaseRelations, juvenile.parentRelation);
      case 'caseHandling':
        return choice(juvenile.caseHandlings, juvenile.caseHandling);
      case 'returnPromised':
        return juvenile.returnPromised === null ? null : juvenile.returnPromised ? 'Yes' : 'No';
      case 'releasedToName':
      case 'parentName':
      case 'parentNote':
      case 'statementWarnedBy':
        return juvenile[key];
      default:
        return time(juvenile[key]);
    }
  };
}

const Rows = ({ rows }: { rows: { key: string; label: string; value: string }[] }) => (
  <dl className={styles.facts}>
    {rows.map(({ key, label, value }) => (
      <Row key={key} label={label} value={value} />
    ))}
  </dl>
);
const Row = ({ label, value }: { label: string; value: string }) => (
  <>
    <dt>{label}</dt>
    <Dd>{value}</Dd>
  </>
);

/** A juvenile's parts as they stand, by group. The parent and the court are said also when nobody is recorded as told. */
export function JuvenileFacts({ record, read }: { record: ArrestCustodyRecord; read: ReadPart }) {
  const juvenile = record.juvenile;
  if (!juvenile?.applies) return null;
  const labels = custodyLabels(record.answer ?? '');
  // Released to one who must be told, the parent was told by it: "Not recorded" would say that nobody was.
  const toldByRelease =
    !juvenile.parentToldAt &&
    record.releasedAt !== null &&
    juvenile.parentRelations.some((r) => r.code === juvenile.releasedToRelation);
  const always: readonly JuvenileKey[] = ['parentName', 'parentToldAt', 'courtOfficeToldAt', 'caseHandling'];
  const inOffice = record.answer === 'ProcessingOffice';
  return groups.map(({ id, title, keys }) => {
    const rows = keys.flatMap((key: JuvenileKey) => {
      const value =
        key === 'parentToldAt' && toldByRelease ? 'When the juvenile was released to them' : (read(key) ?? undefined);
      return value !== undefined || always.includes(key) || (id === 'office' && inOffice)
        ? [{ key, label: labels[key], value: value ?? 'Not recorded' }]
        : [];
    });
    return (
      rows.length > 0 && (
        <div key={id}>
          <h3 className={styles.subTitle}>{title}</h3>
          <Rows rows={rows} />
        </div>
      )
    );
  });
}

/**
 * What stands from when the arrest was a juvenile's, or was taken for one: a date was corrected since, or another person
 * put on it. Shown so that nobody wonders where it went, and with whose names are left out.
 */
export function StandingFacts({ record, read }: { record: ArrestCustodyRecord; read: ReadPart }) {
  const juvenile = standing(record);
  const labels = custodyLabels(record.answer ?? '');
  const rows = standingKeys(record).map((key) => ({
    key,
    label: labels[key].replace(/\?$/, ''),
    value: read(key) ?? '',
  }));
  if (!juvenile || (rows.length === 0 && !juvenile.namesWithheld)) return null;
  return (
    <div>
      <h3 className={styles.subTitle}>Recorded as a juvenile&rsquo;s</h3>
      <p className={styles.custodyNote}>
        By the dates on file this is not a juvenile&rsquo;s arrest. What was recorded as one stays until it is cleared.
      </p>
      {juvenile.namesWithheld && (
        <p className={styles.custodyNote}>
          The names of the juvenile&rsquo;s relatives are recorded and withheld from you: only a user who may see
          juveniles&rsquo; records sees them.
        </p>
      )}
      {rows.length > 0 && <Rows rows={rows} />}
    </div>
  );
}

export interface JuvenileFieldsProps {
  formId: string;
  record: ArrestCustodyRecord;
  typed: TypedCustody;
  asked: ReadonlySet<FieldKey>;
  errors: Record<string, string>;
  isReadOnly: boolean;
  onChange: (key: JuvenileTyped, value: string) => void;
  /** The form's own date-and-time field, with the choice for a time that happened twice. */
  timeField: (key: TimeKey) => ReactNode;
}
/** The parts that are typed as text or chosen. */
type JuvenileTyped = Exclude<JuvenileKey, TimeKey>;

/** One field of a juvenile's part that is no time; nothing when it is not asked. */
export function JuvenileField({ name, ...props }: JuvenileFieldsProps & { name: JuvenileTyped }) {
  const { formId, record, typed, asked, errors, isReadOnly, onChange } = props;
  const juvenile = record.juvenile;
  if (!juvenile || !asked.has(name)) return null;
  const common = {
    id: fieldId(formId, name),
    label: custodyLabels(typed.answer)[name],
    error: errors[name],
  };
  const change = (value: string) => onChange(name, value);
  const choice = (options: readonly { code: string; label: string }[]) => (
    <SelectField
      {...common}
      options={[{ id: '', label: 'Not recorded' }, ...options.map((o) => ({ id: o.code, label: o.label }))]}
      selectedKey={typed[name]}
      onSelectionChange={change}
      isDisabled={isReadOnly}
    />
  );
  // Sent back as it was shown, the text stays as recorded: any other would be refused.
  const withheld = victimWithheld(record, name);
  const personName = (
    <TextField
      {...common}
      maxLength={custodyLimits.name}
      autoCapitalize="words"
      spellCheck={false}
      value={typed[name]}
      onChange={change}
      isReadOnly={isReadOnly || withheld}
      description={withheld ? textWithheldHint : undefined}
    />
  );
  switch (name) {
    case 'processingOfficeId':
    case 'juvenileFacilityId': {
      const office = name === 'processingOfficeId';
      return (
        <PicklistSelect
          {...common}
          picklist={office ? ArrestPicklists.juvenileProcessingOffice : ArrestPicklists.juvenileFacility}
          value={typed[name]}
          onChange={change}
          isReadOnly={isReadOnly}
          loadedId={(office ? juvenile.processingOfficeId : juvenile.facilityId) ?? ''}
          whenEmpty={office ? noProcessingOffices : noJuvenileFacilities}
        />
      );
    }
    case 'releasedToRelation':
      return choice(juvenile.releaseRelations);
    case 'parentRelation':
      return choice(juvenile.parentRelations);
    case 'caseHandling':
      return choice(juvenile.caseHandlings);
    case 'returnPromised':
      return (
        <ChoiceField
          {...common}
          options={yesNo}
          value={typed.returnPromised}
          onChange={change}
          isReadOnly={isReadOnly}
        />
      );
    case 'parentNote':
      return (
        <div className={styles.wide}>
          <TextField
            {...common}
            multiline
            rows={2}
            maxLength={custodyLimits.parentNote}
            value={typed.parentNote}
            onChange={change}
            isReadOnly={isReadOnly || withheld}
            description={withheld ? textWithheldHint : undefined}
          />
        </div>
      );
    default:
      return personName;
  }
}

/** What is asked of every juvenile, whatever the answer, under its headings. */
export function JuvenileFields(props: JuvenileFieldsProps) {
  const { formId, record, asked, timeField } = props;
  const law = record.juvenile?.noticeLaw;
  return groups.map(({ id, title, keys }) => {
    const shown = keys.filter((key: JuvenileKey) => asked.has(key));
    if (shown.length === 0) return null;
    const headingId = `${formId}-juvenile-${id}`;
    return (
      <div key={id} role="group" aria-labelledby={headingId}>
        <h3 id={headingId} className={styles.subTitle}>
          {title}
        </h3>
        {id === 'parent' && law && <p className={styles.custodyNote}>{noticeText(law)}</p>}
        <div className={styles.custodyFields}>
          {shown.map((key: JuvenileKey) =>
            isTime(key) ? timeField(key) : <JuvenileField key={key} {...props} name={key} />,
          )}
        </div>
      </div>
    );
  });
}

const isTime = (key: JuvenileKey): key is Extract<JuvenileKey, TimeKey> => key.endsWith('At');

/** From when the processing office's hours are counted, for the clock's own words. */
export function officeFrom(record: ArrestCustodyRecord): 'unanswered' | 'noArrival' | undefined {
  if (!record.juvenile?.applies || recordedTime(record, 'processingInAt')) return undefined;
  return record.answer ? 'noArrival' : 'unanswered';
}
