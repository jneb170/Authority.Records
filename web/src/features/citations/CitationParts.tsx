// The rest of the citation's form while it is edited under the lock (Documents/specs/web-citations.md, "Record", PR 4):
// the vehicle, the violation with its flags, the court appearance, the officer or complainant, the acknowledgement and
// bond, and the state's own form fields. Each is the citation's own record, so each is shown whatever else the user may
// read; the locations it names need location.read, and the officer's name record name.read. What the state's law adds
// (the docket and page of its printed form, a demand for an earlier hearing) comes only from the server's StateProfile
// answers (`hasStateCitationForm`, `citationMinimumWaivedOnEarlierHearingDemand`), never from the state's code here.
// The save is citationForm.ts's: a part untouched goes back exactly as read.
import type { ReactNode } from 'react';
import { useController, useWatch, type Control, type UseFormReturn } from 'react-hook-form';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { X } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { locationQuery } from '../../api/lookups';
import { Button } from '../../components/Button';
import { CheckboxField } from '../../components/fields';
import { FormDateTimeField, FormTextField, fieldId } from '../../components/form';
import { LocationPicker, locationLine, locationSub } from '../../components/LocationPicker';
import { ProblemMessage } from '../../components/ProblemMessage';
import { NameSearch } from '../arrests/ArresteePicker';
import { PicklistField } from '../arrests/PicklistField';
import { recentLabel } from '../recent/recentList';
import { useNoteUsed, useRecordField } from '../recent/recordFields';
import { CitationPicklists, violationFlagsQuery, type Citation, type ViolationFlag } from './api';
import { partWidths, type CitationFormValues } from './citationForm';
import { otherZoneLabel, recordedInAnotherZone } from '../../time/zonedTime';
import styles from './citations.module.css';
import { Dd } from '../../components/Value';

export const officerSearchId = 'citation-officer-search';

export interface PartsProps {
  formId: string;
  form: UseFormReturn<CitationFormValues>;
  /** Editing under the lock; otherwise the values typed are shown read only (an edit that ended unsaved). */
  editing: boolean;
  /** The values as loaded: the picklist values to keep as options. */
  loaded: CitationFormValues;
  citation: Citation;
  settings: AgencySettings;
  canReadNames: boolean;
  canReadLocations: boolean;
  canCreateLocations: boolean;
  canReadPicklists: boolean;
  onActivity: () => void;
}

/** A checkbox bound to the form, with the id the error summary links to. */
function FormCheckbox({
  formId,
  control,
  name,
  label,
  isReadOnly,
}: {
  formId: string;
  control: Control<CitationFormValues>;
  name: 'vCommercial' | 'vHazmat' | 'fEarlierHearing';
  label: string;
  isReadOnly: boolean;
}) {
  const { field, fieldState } = useController({ name, control });
  return (
    <div>
      <CheckboxField
        id={fieldId(formId, name)}
        label={label}
        isSelected={field.value}
        onChange={field.onChange}
        onBlur={field.onBlur}
        isReadOnly={isReadOnly}
        error={fieldState.error?.message}
      />
    </div>
  );
}

export function VehicleFields({ formId, form, editing, loaded }: PartsProps) {
  const common = { formId, control: form.control, isReadOnly: !editing };
  return (
    <div className={styles.grid}>
      <FormTextField
        {...common}
        name="vPlateNumber"
        label="Plate number"
        maxLength={partWidths.vPlateNumber}
        mono
        autoComplete="off"
      />
      <PicklistField
        {...common}
        name="vPlateStateId"
        label="Plate state"
        picklist={CitationPicklists.state}
        loadedId={loaded.vPlateStateId}
      />
      <FormTextField {...common} name="vPlateYear" label="Plate year" maxLength={4} inputMode="numeric" mono />
      <FormTextField {...common} name="vModelYear" label="Model year" maxLength={4} inputMode="numeric" mono />
      <FormTextField {...common} name="vMake" label="Make" maxLength={partWidths.vMake} />
      <FormTextField {...common} name="vStyle" label="Style" maxLength={partWidths.vStyle} />
      <FormTextField {...common} name="vColor" label="Color" maxLength={partWidths.vColor} />
      <div className={styles.wide}>
        <FormCheckbox {...common} name="vCommercial" label="Commercial vehicle" />
        <FormCheckbox {...common} name="vHazmat" label="Hazardous material" />
      </div>
    </div>
  );
}

export function ViolationFields(props: PartsProps) {
  const { formId, form, editing, loaded } = props;
  const common = { formId, control: form.control, isReadOnly: !editing };
  return (
    <>
      <div className={styles.grid}>
        <PicklistField
          {...common}
          name="fSourceTypeId"
          label="Violation source"
          picklist={CitationPicklists.violationSource}
          loadedId={loaded.fSourceTypeId}
        />
        <FormTextField {...common} name="fSection" label="Section" maxLength={partWidths.fSection} mono />
        <PicklistField
          {...common}
          name="fGroupId"
          label="Violation group"
          picklist={CitationPicklists.violationGroup}
          loadedId={loaded.fGroupId}
        />
        <div className={styles.wide}>
          <FormTextField {...common} name="fPrimary" label="Primary violation" maxLength={partWidths.fPrimary} />
        </div>
        <FormTextField {...common} name="fSpeed" label="Speed (mph)" inputMode="numeric" maxLength={9} mono />
        <FormTextField {...common} name="fZone" label="Zone (mph)" maxLength={9} mono />
        <PicklistField
          {...common}
          name="fSpeedBandId"
          label="Speed band"
          picklist={CitationPicklists.speedBand}
          loadedId={loaded.fSpeedBandId}
        />
        <div className={styles.wide}>
          <FormTextField
            {...common}
            name="fOther"
            label="Other violations"
            multiline
            rows={3}
            maxLength={partWidths.fOther}
          />
        </div>
        <div className={styles.wide}>
          <FormTextField
            {...common}
            name="fOccurredAt"
            label="Occurred at"
            maxLength={partWidths.fOccurredAt}
            help="Where the violation happened, as written on the citation."
          />
        </div>
      </div>
      <FlagsField {...props} />
    </>
  );
}

/**
 * The violation flags as boxes, in the catalogue's sections and order (GET /citations/violation-flags): the ones ticked
 * by hand are the form's; one a charge brought is shown ticked and cannot be changed here (the server keeps it).
 */
function FlagsField({ formId, form, editing, citation }: PartsProps) {
  const { data: catalogue, error } = useQuery(violationFlagsQuery());
  const value = useWatch({ control: form.control, name: 'violationFlags' });
  const ticked = new Set(value.split(',').filter(Boolean));
  const fromCharge = new Set((citation.violationFlags ?? []).filter((f) => f.source === 'Charge').map((f) => f.key));
  const id = fieldId(formId, 'violationFlags');
  if (error) return <ProblemMessage error={error} action="Could not load the violation flags" />;
  if (!catalogue) return <p aria-busy="true">Loading the violation flags…</p>;
  const toggle = (key: string, on: boolean) => {
    // From the form's value now, not this render's: two quick presses each count.
    const next = new Set(form.getValues('violationFlags').split(',').filter(Boolean));
    if (on) next.add(key);
    else next.delete(key);
    form.setValue('violationFlags', [...next].sort().join(','), { shouldDirty: true });
  };
  return (
    <div id={id} tabIndex={-1}>
      <h3 className={styles.subTitle}>Violation flags</h3>
      {sections(catalogue).map(([title, flags]) => (
        <fieldset key={title} className={styles.flagSection}>
          <legend>{title}</legend>
          <div className={styles.flagGrid}>
            {flags.map((f) =>
              fromCharge.has(f.key) ? (
                <CheckboxField key={f.key} label={`${f.label} (from a charge)`} isSelected isReadOnly />
              ) : (
                <CheckboxField
                  key={f.key}
                  label={f.label}
                  isSelected={ticked.has(f.key)}
                  onChange={(on) => toggle(f.key, on)}
                  isReadOnly={!editing}
                />
              ),
            )}
          </div>
        </fieldset>
      ))}
      {form.formState.errors.violationFlags && (
        <p className={styles.fieldError}>{form.formState.errors.violationFlags.message}</p>
      )}
    </div>
  );
}

/** The catalogue's flags by section, in its order. */
export function sections(catalogue: ViolationFlag[]): [string, ViolationFlag[]][] {
  const out = new Map<string, ViolationFlag[]>();
  for (const f of catalogue) out.set(f.sectionTitle, [...(out.get(f.sectionTitle) ?? []), f]);
  return [...out];
}

export function CourtAppearanceFields(props: PartsProps) {
  const { formId, form, editing, citation, settings } = props;
  const zone = settings.timeZoneId;
  const common = { formId, control: form.control, isReadOnly: !editing };
  const { field: appearanceAt } = useController({ name: 'fAppearanceLocationId', control: form.control });
  // The court's docket time, stored as typed with a zone and never resolved to an instant, so there is no "Which 1:30?".
  const stored = citation.offenseDetails?.courtAppearanceDateTime;
  // The zone comes as its label (CST); one that is neither of the agency's zone's labels was entered in another zone.
  // The field names the zone beside the time, so only that case needs a word.
  const otherZone = stored ? otherZoneLabel(citation.courtAppearanceZone, zone) : undefined;
  return (
    <div className={styles.grid}>
      <FormDateTimeField
        {...common}
        name="fAppearance"
        label="Court appearance date and time"
        timeZone={zone}
        showNow={false}
        recordedIn={otherZone ? { value: form.formState.defaultValues?.fAppearance ?? '', zone: otherZone } : undefined}
        description={otherZone && recordedInAnotherZone(otherZone)}
      />
      {settings.citationMinimumWaivedOnEarlierHearingDemand && (
        <div className={styles.wide}>
          <FormCheckbox {...common} name="fEarlierHearing" label="Defendant demanded an earlier hearing" />
        </div>
      )}
      {props.canReadLocations && (
        <div className={styles.wide}>
          {editing ? (
            <LocationPicker
              id={fieldId(formId, 'fAppearanceLocationId')}
              label="Appearance location"
              value={appearanceAt.value || null}
              onChange={(id) => {
                props.onActivity();
                appearanceAt.onChange(id ?? '');
              }}
              canRead={props.canReadLocations}
              canCreate={props.canCreateLocations}
              canReadPicklists={props.canReadPicklists}
              agencyState={settings.state}
              error={form.formState.errors.fAppearanceLocationId?.message}
              takesRecent
              saved={form.formState.defaultValues?.fAppearanceLocationId}
            />
          ) : (
            <LocationFact label="Appearance location" id={appearanceAt.value || null} />
          )}
        </div>
      )}
    </div>
  );
}

export function OfficerFields({ formId, form, editing, canReadNames, onActivity }: PartsProps) {
  const common = { formId, control: form.control, isReadOnly: !editing };
  const [sourceId, sourceNumber] = useWatch({
    control: form.control,
    name: ['oSourceNameId', 'oSourceNameRecordNumber'],
  });
  const setSource = (id: string, recordNumber: string) => {
    onActivity();
    form.setValue('oSourceNameId', id, { shouldDirty: true });
    form.setValue('oSourceNameRecordNumber', recordNumber, { shouldDirty: true });
  };
  /** Takes the officer from a name record. As the classic page: it fills the officer's name only when none is typed. */
  const takeFrom = (id: string, recordNumber: number, label: string) => {
    setSource(id, String(recordNumber));
    if (!form.getValues('oName').trim())
      form.setValue('oName', label, { shouldDirty: true, shouldValidate: form.formState.isSubmitted });
  };
  const noteUsed = useNoteUsed();
  const recent = useRecordField({
    kind: 'person',
    label: 'Officer',
    hint: 'Drop here to take the officer from this name record.',
    enabled: editing && canReadNames,
    value: sourceId,
    saved: form.formState.defaultValues?.oSourceNameId,
    take: (record) => {
      const name = form.getValues('oName');
      const label = recentLabel(record);
      if (sourceId === record.recordId && name.trim())
        return { text: `The officer is already taken from the name record of ${label}.` };
      takeFrom(record.recordId, record.recordNumber, label);
      const filled = form.getValues('oName');
      return {
        text: `Officer taken from the name record of ${label}.`,
        undo: () => {
          setSource(sourceId, sourceNumber);
          // A name typed since is the user's own.
          if (form.getValues('oName') === filled)
            form.setValue('oName', name, { shouldDirty: true, shouldValidate: form.formState.isSubmitted });
        },
      };
    },
  });
  const sourceText = sourceNumber ? `Name record #${sourceNumber}` : 'A name record';
  return (
    <>
      <div className={styles.grid}>
        <FormTextField
          {...common}
          name="oName"
          label="Officer name"
          maxLength={partWidths.oName}
          description="Required once any officer field is filled."
        />
        <FormTextField {...common} name="oTitle" label="Title" maxLength={partWidths.oTitle} />
        <FormTextField {...common} name="oBadge" label="Badge or ID" maxLength={partWidths.oBadge} mono />
        <FormTextField {...common} name="oUnit" label="Unit" maxLength={partWidths.oUnit} mono />
      </div>
      {/* The name record is another record type: without name.read it is not shown, and goes back as read. */}
      {canReadNames && (
        <div {...recent.fieldProps} className={`${styles.defendant} ${recent.fieldProps.className}`}>
          <p id={fieldId(formId, 'oSourceNameId')} tabIndex={-1}>
            <span className={styles.fakeLabel}>Taken from</span>{' '}
            {!sourceId ? (
              'No name record'
            ) : (
              <Link to="/names/$nameId" params={{ nameId: sourceId }}>
                {sourceText}
              </Link>
            )}
            {editing && sourceId && (
              <Button variant="quiet" onPress={() => setSource('', '')} aria-label="Clear the officer’s name record">
                <X aria-hidden="true" />
              </Button>
            )}
          </p>
          {form.formState.errors.oSourceNameId && (
            <p className={styles.fieldError}>{form.formState.errors.oSourceNameId.message}</p>
          )}
          {editing && (
            <NameSearch
              id={officerSearchId}
              given={recent.given}
              label={sourceId ? 'Take the officer from another name record' : 'Take the officer from a name record'}
              onActivity={onActivity}
              onChoose={(n) => {
                noteUsed('Name', n.id);
                takeFrom(n.id, n.recordNumber, n.label);
              }}
            />
          )}
          {recent.taken}
          {recent.note}
        </div>
      )}
    </>
  );
}

export function AcknowledgementFields({ formId, form, editing }: PartsProps) {
  const common = { formId, control: form.control, isReadOnly: !editing };
  // The server's labels and no hint of what to type: what a refusal to sign means is the law's, not this form's.
  return (
    <div className={styles.grid}>
      <FormTextField {...common} name="fAffidavitDate" label="Affidavit signed" type="date" />
      <FormTextField
        {...common}
        name="fComplainantSig"
        label="Complainant signature"
        maxLength={partWidths.fComplainantSig}
      />
      <FormTextField
        {...common}
        name="fDefendantSig"
        label="Defendant signature"
        maxLength={partWidths.fDefendantSig}
      />
      <FormTextField {...common} name="fReceipt" label="Receipt number" maxLength={partWidths.fReceipt} mono />
      <div className={styles.wide}>
        <FormTextField
          {...common}
          name="fBondNotes"
          label="Accepted bond notes"
          multiline
          rows={2}
          maxLength={partWidths.fBondNotes}
        />
      </div>
    </div>
  );
}

/**
 * The docket and page of the state's own printed form: edited only where the agency's state has one; elsewhere a value
 * the record already holds is shown read only (the server neither writes nor removes it outside that state).
 */
export function StateFormFields({ formId, form, editing, settings }: PartsProps) {
  const common = { formId, control: form.control, isReadOnly: !editing || !settings.hasStateCitationForm };
  return (
    <div className={styles.grid}>
      <FormTextField {...common} name="tDocket" label="Docket number" maxLength={partWidths.tDocket} mono />
      <FormTextField {...common} name="tPage" label="Page number" maxLength={partWidths.tPage} mono />
    </div>
  );
}

export function Facts({ rows }: { rows: [string, ReactNode][] }) {
  return (
    <dl className={styles.facts}>
      {rows.map(([term, value]) => (
        <div key={term} style={{ display: 'contents' }}>
          <dt>{term}</dt>
          <Dd>{value}</Dd>
        </div>
      ))}
    </dl>
  );
}

/** A location the citation holds by id (location.read): its address, linked to its record. */
export function LocationFact({ label, id }: { label: string; id: string | null | undefined }) {
  const { data, error } = useQuery({ ...locationQuery(id ?? ''), enabled: Boolean(id) });
  let value: ReactNode = '—';
  if (id && data)
    value = (
      <Link to="/locations/$locationId" params={{ locationId: id }}>
        {[locationLine(data), locationSub(data)].filter(Boolean).join(', ')}
      </Link>
    );
  else if (id && error) value = 'Could not be read';
  else if (id) value = 'Loading…';
  return <Facts rows={[[label, value]]} />;
}
