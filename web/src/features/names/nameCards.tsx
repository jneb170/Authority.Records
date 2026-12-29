// The name's cards, shared by the profile (read and edit) and the new-name form: the field cards under React Hook
// Form, and the read-only pieces (cards, labelled facts, addresses).
import type { ReactNode } from 'react';
import { useController, type Control } from 'react-hook-form';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { MapPin } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { LocationPicker } from '../../components/LocationPicker';
import { SelectField } from '../../components/fields';
import { locationQuery, NamePicklists, type Name } from './api';
import { fieldId } from '../../components/form';
import { FormHeightField } from '../../components/HeightField';
import { Card, FormCheckbox, FormPicklist, FormText, SsnField, formId } from './nameFields';

export { Card };
import { fingerprintMaxLength, modusOperandiMaxLength, nameFormLabels, type NameFormValues } from './nameForm';
import { usePicklistOptions } from './picklists';
import { IdentifiersCard, OrganizationTypeField, PremisesCard } from './organizations/OrganizationCreateFields';
import styles from './names.module.css';
import { Dd } from '../../components/Value';
import { typedInCapitals } from '../../components/keyboardKinds';

export type LabelOf = (type: string, id: string | null | undefined) => string | undefined;

export function NameFields({
  control,
  isReadOnly,
  isPerson,
  name,
  labelOf,
  nameType,
  onNameType,
  organizationRequired,
  showIdentifierErrors = false,
}: {
  control: Control<NameFormValues>;
  isReadOnly: boolean;
  isPerson: boolean;
  /** The stored record when editing; none for a new name. */
  name?: Name | undefined;
  labelOf: LabelOf;
  nameType: string;
  onNameType: (t: string) => void;
  /**
   * On create only: what the agency requires of a new organization (OrganizationRequiredFields, roadmap 1.13 D18). Its
   * presence also asks for the organization's own parts: the type first, the premises and the identifiers.
   */
  organizationRequired?: readonly string[] | undefined;
  /** The identifier entries' own errors, once a create was tried. */
  showIdentifierErrors?: boolean;
}) {
  const b = { control, isReadOnly };
  const newOrganization = !isPerson && !name && organizationRequired !== undefined;
  // An organization holding a type or a closed date cannot become a person: the server refuses it (roadmap 1.13, D2).
  // The profile's "Type and closed date" card clears them first.
  const staysOrganization = name?.nameType === 'Business' && (name.organizationType != null || name.closedOn != null);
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
      <Card id="name-identity" title={isPerson ? 'Identity' : 'Organization'}>
        <div className={styles.fieldGrid}>
          {!isReadOnly && (
            <SelectField
              id={fieldId(formId, 'nameType')}
              label="Name type"
              help="An organization is any business, school, bank, church, government office or other agency."
              options={[
                { id: 'Person', label: 'Person' },
                { id: 'Business', label: 'Organization' },
              ]}
              selectedKey={nameType}
              onSelectionChange={onNameType}
              isDisabled={staysOrganization}
              description={
                staysOrganization
                  ? 'An organization with a type or a closed date cannot become a person: clear them under Type and closed date first.'
                  : undefined
              }
            />
          )}
          {isPerson && <FormCheckbox {...b} name="isUnidentified" label="Unidentified person (John or Jane Doe)" />}
          {/* D2: an organization's type first, then its name. */}
          {newOrganization && (
            <OrganizationTypeField control={control} isRequired={organizationRequired.includes('Type')} />
          )}
          <FormText
            {...b}
            name="lastOrBusinessName"
            label={isPerson ? 'Last name' : 'Organization name'}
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

      {newOrganization && <PremisesCard control={control} isRequired={organizationRequired.includes('Premises')} />}

      <Card id="name-phones" title="Phone numbers">
        <div className={styles.phoneGrid}>
          <FormText
            {...b}
            name="primaryPhone"
            label="Primary phone"
            type="tel"
            maxLength={25}
            description={
              newOrganization && organizationRequired.includes('Phone')
                ? 'This agency requires one phone number for an organization.'
                : undefined
            }
          />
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
              <FormHeightField {...b} formId={formId} name="height" label={nameFormLabels.height} />
              <FormText {...b} name="weightLbs" label={nameFormLabels.weightLbs} inputMode="numeric" maxLength={4} />
              <FormPicklist {...pick(NamePicklists.hairColor, 'hairColorId', name?.hairColorId)} options={hairs} />
              <FormPicklist {...pick(NamePicklists.eyeColor, 'eyeColorId', name?.eyeColorId)} options={eyes} />
              <FormPicklist {...pick(NamePicklists.skinTone, 'skinToneId', name?.skinToneId)} options={skins} />
            </div>
          </Card>

          <Card id="name-identification" title="Identification">
            <div className={styles.fieldGrid}>
              <SsnField control={control} isReadOnly={isReadOnly} masked={name?.socialSecurityNumber} />
              <FormText
                {...b}
                {...typedInCapitals}
                name="fbiNumber"
                label="FBI number"
                maxLength={20}
                mono
                autoComplete="off"
              />
              <FormText
                {...b}
                {...typedInCapitals}
                name="localNumber"
                label="Local number"
                maxLength={20}
                mono
                autoComplete="off"
              />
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

      {newOrganization && <IdentifiersCard control={control} showErrors={showIdentifierErrors} />}

      {name && <AddressFields control={control} isReadOnly={isReadOnly} />}
    </>
  );
}

/**
 * The primary and secondary address under the lock, each chosen from the location index or created there
 * (`LocationPicker`), as the Blazor page's `LocationSearchModal`. Read only (a lapsed or lost lock) they show as the
 * form holds them, which is what would be saved. A role without location.read cannot search, so the addresses go back
 * as they are.
 */
function AddressFields({ control, isReadOnly }: { control: Control<NameFormValues>; isReadOnly: boolean }) {
  const primary = useController({ name: 'primaryLocationId', control });
  const secondary = useController({ name: 'secondaryLocationId', control });
  if (isReadOnly)
    return <AddressFacts primary={primary.field.value as string} secondary={secondary.field.value as string} />;
  return (
    <Card id="name-addresses" title="Addresses">
      <div className={styles.addressFields}>
        <AddressPicker control={control} name="primaryLocationId" />
        <AddressPicker control={control} name="secondaryLocationId" />
      </div>
    </Card>
  );
}

function AddressPicker({
  control,
  name,
}: {
  control: Control<NameFormValues>;
  name: 'primaryLocationId' | 'secondaryLocationId';
}) {
  const user = useCurrentUser();
  const { data: settings } = useAgencySettings();
  const { field, fieldState } = useController({ name, control });
  const canRead = hasPermission(user, Permissions.locationRead);
  return (
    <LocationPicker
      id={fieldId(formId, name)}
      label={nameFormLabels[name]}
      value={field.value || null}
      onChange={(locationId) => {
        field.onChange(locationId ?? '');
        field.onBlur();
      }}
      canRead={canRead}
      canCreate={canRead && hasPermission(user, Permissions.locationWrite)}
      canReadPicklists={hasPermission(user, Permissions.picklistRead)}
      agencyState={settings?.state ?? ''}
      error={fieldState.error?.message}
    />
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
      <Dd className={empty ? styles.empty : mono ? styles.mono : undefined}>{empty ? 'None' : children}</Dd>
    </div>
  );
}

export function phone(number: string | null | undefined, extension: string | null | undefined) {
  if (!number) return undefined;
  return extension ? `${number} ext. ${extension}` : number;
}

export function Addresses({ name }: { name: Name }) {
  return <AddressFacts primary={name.primaryLocationId} secondary={name.secondaryLocationId} />;
}

function AddressFacts({
  primary,
  secondary,
}: {
  primary: string | null | undefined;
  secondary: string | null | undefined;
}) {
  return (
    <Card id="name-addresses" title="Addresses">
      <Facts>
        <Fact label="Primary address">{primary && <Address id={primary} />}</Fact>
        <Fact label="Secondary address">{secondary && <Address id={secondary} />}</Fact>
      </Facts>
    </Card>
  );
}

/**
 * One address line, asked for only with location.read: a refused read is recorded as an attempt. A failure to read it
 * (the location is gone) affects this field only.
 */
function Address({ id }: { id: string }) {
  const canRead = hasPermission(useCurrentUser(), Permissions.locationRead);
  const { data, error } = useQuery({ ...locationQuery(id), enabled: canRead });
  if (!canRead) return <span className={styles.empty}>Your role cannot read locations</span>;
  if (error)
    return (
      <span className={styles.empty}>
        {isProblem(error, ProblemCodes.notFound) ? 'Address not found' : 'You cannot open this address'}
      </span>
    );
  if (!data)
    return (
      <span aria-busy="true" className={styles.empty}>
        Loading…
      </span>
    );
  return (
    <span className={styles.address}>
      <span>
        <MapPin aria-hidden="true" width="0.9em" height="0.9em" />{' '}
        {data.streetLine || data.streetAddress || data.address}
      </span>
      <span className={styles.muted}>{[data.city, data.zip].filter(Boolean).join(' ')}</span>
      {/* Alone on its line: a target of its own (roadmap 1.23, R2). */}
      <Link className="standaloneLink" to="/locations/$locationId" params={{ locationId: data.id }}>
        Open the location
      </Link>
    </span>
  );
}
