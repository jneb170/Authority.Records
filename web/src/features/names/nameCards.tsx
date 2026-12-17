// The name's cards, shared by the profile (read and edit) and the new-name form: the field cards under React Hook
// Form, and the read-only pieces (cards, labelled facts, addresses).
import type { ReactNode } from 'react';
import type { Control } from 'react-hook-form';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { MapPin } from 'lucide-react';
import { isProblem, ProblemCodes } from '../../api/problems';
import { SelectField } from '../../components/fields';
import { locationQuery, NamePicklists, type Name } from './api';
import { fieldId } from '../../components/form';
import { FormCheckbox, FormPicklist, FormText, SsnField, formId } from './nameFields';
import { fingerprintMaxLength, modusOperandiMaxLength, nameFormLabels, type NameFormValues } from './nameForm';
import { usePicklistOptions } from './picklists';
import styles from './names.module.css';

export type LabelOf = (type: string, id: string | null | undefined) => string | undefined;

export function NameFields({
  control,
  isReadOnly,
  isPerson,
  name,
  labelOf,
  nameType,
  onNameType,
}: {
  control: Control<NameFormValues>;
  isReadOnly: boolean;
  isPerson: boolean;
  /** The stored record when editing; none for a new name. */
  name?: Name | undefined;
  labelOf: LabelOf;
  nameType: string;
  onNameType: (t: string) => void;
}) {
  const b = { control, isReadOnly };
  const pick = (type: string, field: keyof NameFormValues, stored: string | null | undefined) => ({
    ...b,
    name: field,
    label: nameFormLabels[field],
    storedId: stored,
    storedLabel: labelOf(type, stored),
  });
  const suffixes = usePicklistOptions(NamePicklists.suffix).options;
  const sexes = usePicklistOptions(NamePicklists.sex).options;
  const races = usePicklistOptions(NamePicklists.race).options;
  const ethnicities = usePicklistOptions(NamePicklists.ethnicity).options;
  const hairs = usePicklistOptions(NamePicklists.hairColor).options;
  const eyes = usePicklistOptions(NamePicklists.eyeColor).options;
  const skins = usePicklistOptions(NamePicklists.skinTone).options;
  const states = usePicklistOptions(NamePicklists.state).options;

  return (
    <>
      <Card id="name-identity" title={isPerson ? 'Identity' : 'Business'}>
        <div className={styles.fieldGrid}>
          {!isReadOnly && (
            <SelectField
              id={fieldId(formId, 'nameType')}
              label="Name type"
              options={[
                { id: 'Person', label: 'Person' },
                { id: 'Business', label: 'Business' },
              ]}
              selectedKey={nameType}
              onSelectionChange={onNameType}
            />
          )}
          {isPerson && <FormCheckbox {...b} name="isUnidentified" label="Unidentified person (John or Jane Doe)" />}
          <FormText
            {...b}
            name="lastOrBusinessName"
            label={isPerson ? 'Last name' : 'Business name'}
            isRequired
            maxLength={250}
            // As the Blazor pages: a business name is put in name case too.
            nameCase
          />
          {isPerson && (
            <>
              <FormText {...b} name="firstName" label="First name" maxLength={100} nameCase />
              <FormText {...b} name="middleName" label="Middle name" maxLength={100} nameCase />
              <FormPicklist {...pick(NamePicklists.suffix, 'suffixId', name?.suffixId)} options={suffixes} />
              <FormText {...b} name="dateOfBirth" label="Date of birth" type="date" />
              <FormText
                {...b}
                name="placeOfBirth"
                label="Place of birth"
                maxLength={100}
                placeholder="City, State"
                nameCase
              />
              <FormText {...b} name="deceasedDate" label="Date of death" type="date" />
              <FormCheckbox {...b} name="isCitizen" label="US citizen" />
            </>
          )}
        </div>
      </Card>

      <Card id="name-phones" title="Phone numbers">
        <div className={styles.phoneGrid}>
          <FormText {...b} name="primaryPhone" label="Primary phone" type="tel" maxLength={25} />
          <FormText
            {...b}
            name="primaryPhoneExtension"
            label={nameFormLabels.primaryPhoneExtension}
            inputMode="numeric"
            maxLength={10}
          />
          <FormText
            {...b}
            name="workPhone"
            label={isPerson ? 'Work phone' : 'Secondary phone'}
            type="tel"
            maxLength={25}
          />
          <FormText
            {...b}
            name="workPhoneExtension"
            label={isPerson ? nameFormLabels.workPhoneExtension : 'Secondary ext.'}
            inputMode="numeric"
            maxLength={10}
          />
          <FormText {...b} name="otherPhone" label="Other phone" type="tel" maxLength={25} />
          <FormText
            {...b}
            name="otherPhoneExtension"
            label={nameFormLabels.otherPhoneExtension}
            inputMode="numeric"
            maxLength={10}
          />
        </div>
      </Card>

      {isPerson && (
        <>
          <Card id="name-description" title="Physical description">
            <div className={styles.fieldGrid}>
              <FormPicklist {...pick(NamePicklists.sex, 'sexId', name?.sexId)} options={sexes} />
              <FormPicklist {...pick(NamePicklists.race, 'raceId', name?.raceId)} options={races} />
              <FormPicklist
                {...pick(NamePicklists.ethnicity, 'ethnicityId', name?.ethnicityId)}
                options={ethnicities}
              />
              <div className={styles.pair}>
                <FormText
                  {...b}
                  name="heightFeet"
                  label={nameFormLabels.heightFeet}
                  inputMode="numeric"
                  maxLength={2}
                />
                <FormText
                  {...b}
                  name="heightInches"
                  label={nameFormLabels.heightInches}
                  inputMode="numeric"
                  maxLength={2}
                />
              </div>
              <FormText {...b} name="weightLbs" label={nameFormLabels.weightLbs} inputMode="numeric" maxLength={4} />
              <FormPicklist {...pick(NamePicklists.hairColor, 'hairColorId', name?.hairColorId)} options={hairs} />
              <FormPicklist {...pick(NamePicklists.eyeColor, 'eyeColorId', name?.eyeColorId)} options={eyes} />
              <FormPicklist {...pick(NamePicklists.skinTone, 'skinToneId', name?.skinToneId)} options={skins} />
            </div>
          </Card>

          <Card id="name-identification" title="Identification">
            <div className={styles.fieldGrid}>
              <SsnField control={control} isReadOnly={isReadOnly} masked={name?.socialSecurityNumber} />
              <FormText {...b} name="fbiNumber" label="FBI number" maxLength={20} mono autoComplete="off" />
              <FormText {...b} name="localNumber" label="Local number" maxLength={20} mono autoComplete="off" />
              <FormText
                {...b}
                name="fingerprintClassification"
                label="Fingerprint class"
                maxLength={fingerprintMaxLength}
                mono
                upperCase
              />
              <FormText
                {...b}
                name="driversLicenseNumber"
                label="Driver’s license number"
                upperCase
                maxLength={50}
                mono
                autoComplete="off"
              />
              <FormPicklist
                {...pick(NamePicklists.state, 'driversLicenseStateId', name?.driversLicenseStateId)}
                options={states}
              />
            </div>
          </Card>

          <Card id="name-mo" title="Modus operandi">
            <FormText
              {...b}
              name="modusOperandi"
              label="Modus operandi"
              multiline
              rows={4}
              maxLength={modusOperandiMaxLength}
            />
          </Card>
        </>
      )}

      {name && <Addresses name={name} note="Change the addresses in the classic view." />}
    </>
  );
}

export function Card({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} className={styles.cardTitle}>
        {title}
      </h2>
      {children}
    </section>
  );
}

export function Facts({ children }: { children: ReactNode }) {
  return <dl className={styles.facts}>{children}</dl>;
}

/** A labelled value; an empty one says "None" in muted text rather than leaving a gap. */
export function Fact({ label, mono, children }: { label: string; mono?: boolean; children?: ReactNode }) {
  const empty = children === undefined || children === null || children === '' || children === false;
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <dd className={empty ? styles.empty : mono ? styles.mono : undefined}>{empty ? 'None' : children}</dd>
    </div>
  );
}

export function phone(number: string | null | undefined, extension: string | null | undefined) {
  if (!number) return undefined;
  return extension ? `${number} ext. ${extension}` : number;
}

export function Addresses({ name, note }: { name: Name; note?: string }) {
  return (
    <Card id="name-addresses" title="Addresses">
      <Facts>
        <Fact label="Primary address">{name.primaryLocationId && <Address id={name.primaryLocationId} />}</Fact>
        <Fact label="Secondary address">{name.secondaryLocationId && <Address id={name.secondaryLocationId} />}</Fact>
      </Facts>
      {note && <p className={styles.muted}>{note}</p>}
    </Card>
  );
}

/** One address line. A failure to read it (no location.read, or the location is gone) affects this field only. */
function Address({ id }: { id: string }) {
  const { data, error } = useQuery(locationQuery(id));
  if (error)
    return (
      <span className={styles.empty}>
        {isProblem(error, ProblemCodes.notFound) ? 'Address not found' : 'You cannot open this address'}
      </span>
    );
  if (!data) return <span aria-busy="true">Loading…</span>;
  return (
    <span className={styles.address}>
      <span>
        <MapPin aria-hidden="true" width="0.9em" height="0.9em" />{' '}
        {data.streetLine || data.streetAddress || data.address}
      </span>
      <span className={styles.muted}>{[data.city, data.zip].filter(Boolean).join(' ')}</span>
      <Link to="/locations/$locationId" params={{ locationId: data.id }}>
        Open the location
      </Link>
    </span>
  );
}
