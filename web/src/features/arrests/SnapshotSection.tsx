// The arrestee as they were at the arrest: the snapshot the arrest keeps beside its link to the name record
// (ArrestNameSnapshot; the classic "At Time Of Name" card). Editing it never changes the name record. The SSN is only
// ever the mask the API returned, kept or replaced on the user's word (Documents/specs/web-arrests.md, "Arrestee
// snapshot"). "Copy from the name record" (classic retirement B11; the classic page's "Copy current Name") stages the
// details copied afresh from the linked name on save: the server copies them (refreshAtTimeOfName), so nothing typed
// here goes with it.
import { useController, useWatch, type Control, type FieldPath } from 'react-hook-form';
import { Link } from '@tanstack/react-router';
import { Copy, Undo2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { FormTextField, fieldId } from '../../components/form';
import { FormHeightField } from '../../components/HeightField';
import { SelectField, TextField } from '../../components/fields';
import { ArrestPicklists, type NameSnapshot } from './api';
import { snapshotFields, type ArrestFormValues, type SnapshotValues } from './arrestForm';
import { PicklistField } from './PicklistField';
import { ageOn } from './wallClock';
import styles from './arrests.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';

export interface SnapshotSectionProps {
  formId: string;
  control: Control<ArrestFormValues>;
  isReadOnly: boolean;
  loaded: ArrestFormValues;
  snapshot: NameSnapshot | null | undefined;
  /** The arrest's date ("yyyy-mm-dd…"), for the age at arrest. */
  arrestedOn: string;
  /** The linked name's record, for the link to it. */
  name: { id: string | null | undefined; recordNumber: number | null | undefined };
  /** When the snapshot was last copied from the name, already formatted, and by whom. */
  lastCopied: string | undefined;
  /** name.read: the link to the name record is shown only to a user who may open it. */
  canReadNames: boolean;
  /** location.read: likewise for the locations the addresses were copied from. */
  canReadLocations: boolean;
  /** Another arrestee staged in edit mode: the snapshot will be copied from them on save. */
  replacedBy?: string | undefined;
  /**
   * "Copy from the name record": offered while editing an arrest with a linked name to a reader of names (the server
   * copies under name.read). `onCopy` stages it, or asks first when snapshot edits would be discarded.
   */
  copy?: CopyFromName | undefined;
}

export interface CopyFromName {
  offered: boolean;
  /** The edit is open: a staged copy can be undone. */
  editable: boolean;
  staged: boolean;
  onCopy: () => 'staged' | 'asking';
  onUndo: () => void;
}

/** The ids the copy's controls carry, so focus can move to what stays when one goes. */
export const copySnapshotId = (formId: string) => `${formId}-copy-snapshot`;
export const keepSnapshotId = (formId: string) => `${formId}-keep-snapshot`;

export function SnapshotSection({
  formId,
  control,
  isReadOnly,
  loaded,
  snapshot,
  arrestedOn,
  name,
  lastCopied,
  canReadNames,
  canReadLocations,
  replacedBy,
  copy,
}: SnapshotSectionProps) {
  const common = { formId, control, isReadOnly };
  const nameType = useWatch({ control, name: 'sNameType' });
  const dateOfBirth = useWatch({ control, name: 'sDateOfBirth' });
  const isPerson = nameType !== 'Business';
  // Person-only values on a business stay on screen (with a note), so an error on one is never on a hidden field: the
  // server checks them whatever the type (SaveArrestPageCommandValidator).
  const personValues = useWatch({ control, name: personOnlyFields });
  const strayPersonValues =
    !isPerson && personValues.some((v, i) => Boolean(v) && !(personOnlyFields[i] === 'sIsCitizen' && v === 'no'));
  const showPerson = isPerson || strayPersonValues;
  // Required once the snapshot will be sent: the arrest has one, or something is typed into it (arrestForm.ts).
  const all = useWatch({ control });
  const lastNameRequired = Boolean(snapshot) || snapshotFields.some((f) => (all[f] ?? '') !== loaded[f]);
  const age = ageOn(dateOfBirth, arrestedOn);
  const titleId = `${formId}-sec-snapshot`;

  // Another arrestee staged: the details on screen are the previous person's and are not sent (the server copies the
  // new person's on save), so none of them is shown under the new name, where they would read as theirs.
  if (replacedBy)
    return (
      <section className={styles.card} aria-labelledby={titleId}>
        <h2 id={titleId} className={styles.cardTitle}>
          Arrestee at the time of arrest
        </h2>
        <p className={styles.cardIntro} role="status">
          Will be copied from {replacedBy}&rsquo;s name record when you save. Edit it after saving.
        </p>
      </section>
    );

  // The details copied again from the same name on save: those on screen are replaced, so they are not shown as if
  // they would stay.
  if (copy?.staged)
    return (
      <section className={styles.card} aria-labelledby={titleId}>
        <h2 id={titleId} className={styles.cardTitle} tabIndex={-1}>
          Arrestee at the time of arrest
        </h2>
        <p className={styles.cardIntro} role="status">
          Will be copied again from the name record when you save, replacing the details recorded on this arrest. Edit
          them after saving.
        </p>
        {copy.editable && (
          <div className={styles.linkRow}>
            <Button
              id={keepSnapshotId(formId)}
              variant="quiet"
              onPress={() => {
                copy.onUndo();
                // The button goes with the staged copy: focus moves to the button that stages it again.
                focusWhenPresent(() => document.getElementById(copySnapshotId(formId)));
              }}
            >
              <Undo2 aria-hidden="true" />
              Keep the details recorded
            </Button>
          </div>
        )}
      </section>
    );

  return (
    <section className={styles.card} aria-labelledby={titleId}>
      <h2 id={titleId} className={styles.cardTitle}>
        Arrestee at the time of arrest
      </h2>
      <p className={styles.cardIntro}>
        As recorded on this arrest. Changes here do not change the name record.
        {lastCopied && <> Copied from the name record {lastCopied}.</>}
      </p>
      {canReadNames && (
        <div className={styles.linkRow}>
          {name.id ? (
            <Link to="/names/$nameId" params={{ nameId: name.id }}>
              Name record{name.recordNumber ? ` #${name.recordNumber}` : ''}: its details now
            </Link>
          ) : (
            <span className={styles.muted}>No name record is linked to this arrest.</span>
          )}
          {copy?.offered && name.id && (
            <Button
              id={copySnapshotId(formId)}
              variant="quiet"
              onPress={() => {
                // Staged at once: the button goes, and focus moves to the one that undoes it.
                if (copy.onCopy() === 'staged') focusWhenPresent(() => document.getElementById(keepSnapshotId(formId)));
              }}
            >
              <Copy aria-hidden="true" />
              Copy from the name record
            </Button>
          )}
        </div>
      )}
      {!snapshot && isReadOnly && (
        <p className={styles.muted}>
          No details were recorded for the arrestee at the time. Saving the arrest copies them from the name record.
        </p>
      )}

      <h3 className={styles.subTitle}>Identity</h3>
      <div className={styles.grid}>
        <NameTypeField {...common} />
        <FormTextField
          {...common}
          name="sLastOrBusinessName"
          label={isPerson ? 'Last name' : 'Business name'}
          isRequired={lastNameRequired}
          maxLength={250}
          autoComplete="off"
        />
        {showPerson && (
          <>
            <FormTextField {...common} name="sFirstName" label="First name" maxLength={100} autoComplete="off" />
            <FormTextField {...common} name="sMiddleName" label="Middle name" maxLength={100} autoComplete="off" />
            <PicklistField
              {...common}
              name="sSuffixId"
              label="Suffix"
              picklist={ArrestPicklists.suffix}
              loadedId={loaded.sSuffixId}
            />
          </>
        )}
      </div>

      {strayPersonValues && (
        <p className={styles.muted}>
          The fields below apply to a person. They are kept because they hold values; clear them for a business.
        </p>
      )}
      {showPerson && (
        <>
          <h3 className={styles.subTitle}>Born</h3>
          <div className={styles.grid}>
            <FormTextField {...common} name="sDateOfBirth" label="Date of birth" type="date" />
            <TextField
              label="Age at arrest (computed)"
              value={age === undefined ? '—' : String(age)}
              isReadOnly
              description="From the date of birth and the arrest date. Not a juvenile determination."
            />
            <FormTextField {...common} name="sPlaceOfBirth" label="Place of birth" maxLength={100} />
            <CitizenField {...common} />
            <FormTextField {...common} name="sDeceasedDate" label="Deceased date" type="date" />
          </div>

          <h3 className={styles.subTitle}>Description</h3>
          <div className={styles.grid}>
            <PicklistField
              {...common}
              name="sSexId"
              label="Sex"
              picklist={ArrestPicklists.sex}
              loadedId={loaded.sSexId}
            />
            <PicklistField
              {...common}
              name="sRaceId"
              label="Race"
              picklist={ArrestPicklists.race}
              loadedId={loaded.sRaceId}
            />
            <PicklistField
              {...common}
              name="sEthnicityId"
              label="Ethnicity"
              picklist={ArrestPicklists.ethnicity}
              loadedId={loaded.sEthnicityId}
            />
            <FormHeightField {...common} name="sHeight" />
            <FormTextField {...common} name="sWeightLbs" label="Weight (lbs)" maxLength={4} inputMode="numeric" mono />
            <PicklistField
              {...common}
              name="sHairColorId"
              label="Hair color"
              picklist={ArrestPicklists.hairColor}
              loadedId={loaded.sHairColorId}
            />
            <PicklistField
              {...common}
              name="sEyeColorId"
              label="Eye color"
              picklist={ArrestPicklists.eyeColor}
              loadedId={loaded.sEyeColorId}
            />
          </div>

          <h3 className={styles.subTitle}>Identifiers</h3>
          <div className={styles.grid}>
            <SsnField {...common} storedMask={loaded.sSsnMode === 'keep' ? loaded.sSsn : ''} />
            <FormTextField {...common} name="sFbiNumber" label="FBI number" maxLength={20} mono autoComplete="off" />
            <FormTextField
              {...common}
              name="sLocalNumber"
              label="Local number"
              maxLength={20}
              mono
              autoComplete="off"
            />
            <FormTextField
              {...common}
              name="sDriversLicenseNumber"
              label="License number"
              upperCase
              maxLength={50}
              mono
              autoComplete="off"
            />
            <PicklistField
              {...common}
              name="sDriversLicenseStateId"
              label="License state"
              picklist={ArrestPicklists.state}
              loadedId={loaded.sDriversLicenseStateId}
            />
          </div>
        </>
      )}

      <h3 className={styles.subTitle}>Contact</h3>
      <div className={styles.grid}>
        <FormTextField
          {...common}
          name="sPrimaryPhone"
          label="Primary phone"
          type="tel"
          maxLength={25}
          autoComplete="off"
        />
        <FormTextField
          {...common}
          name="sPrimaryPhoneExtension"
          label="Primary phone extension"
          inputMode="numeric"
          maxLength={10}
          autoComplete="off"
        />
        <FormTextField
          {...common}
          name="sWorkPhone"
          label={isPerson ? 'Work phone' : 'Secondary phone'}
          type="tel"
          maxLength={25}
          autoComplete="off"
        />
        <FormTextField
          {...common}
          name="sWorkPhoneExtension"
          label={isPerson ? 'Work phone extension' : 'Secondary phone extension'}
          inputMode="numeric"
          maxLength={10}
          autoComplete="off"
        />
        <FormTextField
          {...common}
          name="sOtherPhone"
          label="Other phone"
          type="tel"
          maxLength={25}
          autoComplete="off"
        />
        <FormTextField
          {...common}
          name="sOtherPhoneExtension"
          label="Other phone extension"
          inputMode="numeric"
          maxLength={10}
          autoComplete="off"
        />
      </div>

      <h3 className={styles.subTitle}>Addresses</h3>
      <div className={styles.grid}>
        <AddressField
          {...common}
          name="sPrimaryAddress"
          label="Primary address"
          link={canReadLocations ? snapshot?.primaryAddress : undefined}
        />
        <AddressField
          {...common}
          name="sSecondaryAddress"
          label="Secondary address"
          link={canReadLocations ? snapshot?.secondaryAddress : undefined}
        />
      </div>
    </section>
  );
}

const personOnlyFields = [
  'sFirstName',
  'sMiddleName',
  'sSuffixId',
  'sDateOfBirth',
  'sPlaceOfBirth',
  'sIsCitizen',
  'sDeceasedDate',
  'sSexId',
  'sRaceId',
  'sEthnicityId',
  'sHeight',
  'sWeightLbs',
  'sHairColorId',
  'sEyeColorId',
  'sSsn',
  'sFbiNumber',
  'sLocalNumber',
  'sDriversLicenseNumber',
  'sDriversLicenseStateId',
] as const;

type Common = { formId: string; control: Control<ArrestFormValues>; isReadOnly: boolean };
/** A form holding the snapshot's fields: the arrest's, or the citation's defendant (CitationEditing.tsx). */
type SnapshotCommon<T extends SnapshotValues> = { formId: string; control: Control<T>; isReadOnly: boolean };
const snapshotPath = <T extends SnapshotValues>(name: keyof SnapshotValues) => name as FieldPath<T>;

export function NameTypeField<T extends SnapshotValues>({ formId, control, isReadOnly }: SnapshotCommon<T>) {
  const { field } = useController({ name: snapshotPath<T>('sNameType'), control });
  const id = fieldId(formId, 'sNameType');
  if (isReadOnly) return <TextField id={id} label="Name type" value={String(field.value)} isReadOnly />;
  return (
    <SelectField
      id={id}
      label="Name type"
      isRequired
      options={[
        { id: 'Person', label: 'Person' },
        { id: 'Business', label: 'Business' },
      ]}
      selectedKey={field.value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
    />
  );
}

function CitizenField({ formId, control, isReadOnly }: Common) {
  const { field } = useController({ name: 'sIsCitizen', control });
  const id = fieldId(formId, 'sIsCitizen');
  if (isReadOnly)
    return <TextField id={id} label="US citizen" value={field.value === 'yes' ? 'Yes' : 'No'} isReadOnly />;
  return (
    <SelectField
      id={id}
      label="US citizen"
      options={[
        { id: 'no', label: 'No' },
        { id: 'yes', label: 'Yes' },
      ]}
      selectedKey={field.value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
    />
  );
}

/**
 * The SSN: the mask the API returned, kept unless the user replaces it. Replacing opens an empty field, so the stored
 * number is never shown or sent back in any other form than its mask.
 */
export function SsnField<T extends SnapshotValues>({
  formId,
  control,
  isReadOnly,
  storedMask,
}: SnapshotCommon<T> & { storedMask: string }) {
  const mode = useController({ name: snapshotPath<T>('sSsnMode'), control });
  const ssn = useController({ name: snapshotPath<T>('sSsn'), control });
  const id = fieldId(formId, 'sSsn');
  // Each button replaces itself with the other branch, so focus moves to the SSN field that takes its place rather
  // than falling to the page.
  const focusField = () => focusWhenPresent(() => document.getElementById(id));
  if (isReadOnly || mode.field.value === 'keep')
    return (
      <div className={styles.ssn}>
        <TextField
          id={id}
          label="SSN"
          value={storedMask || '—'}
          isReadOnly
          mono
          description={storedMask ? 'Masked. The full number is never shown.' : undefined}
        />
        {!isReadOnly && (
          <Button
            variant="quiet"
            onPress={() => {
              mode.field.onChange('replace');
              ssn.field.onChange('');
              focusField();
            }}
          >
            Replace SSN
          </Button>
        )}
      </div>
    );
  return (
    <div className={styles.ssn}>
      <TextField
        id={id}
        label="SSN"
        value={String(ssn.field.value ?? '')}
        onChange={ssn.field.onChange}
        onBlur={ssn.field.onBlur}
        inputRef={ssn.field.ref}
        error={ssn.fieldState.error?.message}
        mono
        maxLength={11}
        autoComplete="off"
        placeholder="123-45-6789"
        description={
          storedMask
            ? 'Replaces the stored number when you save. Left blank, the stored number is removed.'
            : 'Leave blank if unknown.'
        }
      />
      {storedMask && (
        <Button
          variant="quiet"
          onPress={() => {
            mode.field.onChange('keep');
            ssn.field.onChange(storedMask);
            focusField();
          }}
        >
          Keep current SSN
        </Button>
      )}
    </div>
  );
}

function AddressField({
  formId,
  control,
  isReadOnly,
  name,
  label,
  link,
}: Common & {
  name: 'sPrimaryAddress' | 'sSecondaryAddress';
  label: string;
  link: NameSnapshot['primaryAddress'] | undefined;
}) {
  return (
    <div className={styles.wide}>
      <FormTextField
        formId={formId}
        control={control}
        isReadOnly={isReadOnly}
        name={name}
        label={label}
        multiline
        rows={2}
        maxLength={500}
        description={
          link?.locationId ? (
            <>
              Copied from{' '}
              <Link to="/locations/$locationId" params={{ locationId: link.locationId }}>
                location{link.locationRecordNumber ? ` #${link.locationRecordNumber}` : ''}
              </Link>
              . Only the text is edited here.
            </>
          ) : undefined
        }
      />
    </div>
  );
}
