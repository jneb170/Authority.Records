// The dialogs of the name index detail (NameIndexDetail.tsx, classic retirement B8a): add or correct one detail, or
// record a description. Each checks what it can before sending; the server checks again and decides, and its
// validation errors land on the fields they name.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { DuplicateReviewPanel, duplicateProblem, type DuplicateProblem } from '../../../components/DuplicateReview';
import { SelectField, TextField } from '../../../components/fields';
import { FormDialog } from '../../../components/FormDialog';
import { HeightField } from '../../../components/HeightField';
import { LocationPicker } from '../../../components/LocationPicker';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { heightError, heightInches } from '../../../components/typedHeight';
import { useFocusFirstInvalid } from '../../../components/useFocusFirstInvalid';
import { typedAsName } from '../../../components/keyboardKinds';
import { NamePicklists, picklistQuery, type Name } from '../api';
import { calendarDate } from '../nameDisplay';
import type { Option } from '../picklists';
import { BusinessPicker } from './BusinessPicker';
import {
  ProfilePicklists,
  recordDescriptors,
  saveProfileItem,
  type NameAddress,
  type NameAlias,
  type NameEmail,
  type NameEmployer,
  type NameIdentifier,
  type NameOtherDateOfBirth,
  type NameProfile,
  type NameScarMarkTattoo,
  type ProfileKind,
} from './profileApi';
import styles from '../names.module.css';

/** The longest text each field takes (the commands' validators). */
export const profileLimits = {
  lastOrBusinessName: 250,
  givenName: 100,
  identifier: 50,
  issuingAuthority: 50,
  smtDescription: 500,
  email: 254,
  employerName: 250,
  occupation: 100,
} as const;

/** One kind of detail as the screen names it. */
export const kindText: Record<ProfileKind, { one: string; a: string; added: string }> = {
  aliases: { one: 'alias', a: 'an alias', added: 'Alias' },
  'dates-of-birth': { one: 'date of birth', a: 'a date of birth', added: 'Date of birth' },
  identifiers: { one: 'identifier', a: 'an identifier', added: 'Identifier' },
  'scars-marks-tattoos': { one: 'scar, mark or tattoo', a: 'a scar, mark or tattoo', added: 'Scar, mark or tattoo' },
  addresses: { one: 'address', a: 'an address', added: 'Address' },
  emails: { one: 'e-mail address', a: 'an e-mail address', added: 'E-mail address' },
  employers: { one: 'employer', a: 'an employer', added: 'Employer' },
};

export type Values = Record<string, string>;
export type Errors = Partial<Record<string, string>>;

/** What a dialog is open for: a kind of detail (an item to correct, or none to add), or the description. */
export type Editing =
  | { kind: 'aliases'; item?: NameAlias | undefined }
  | { kind: 'dates-of-birth'; item?: NameOtherDateOfBirth | undefined }
  | { kind: 'identifiers'; item?: NameIdentifier | undefined }
  | { kind: 'scars-marks-tattoos'; item?: NameScarMarkTattoo | undefined }
  | { kind: 'addresses'; item?: NameAddress | undefined }
  | { kind: 'emails'; item?: NameEmail | undefined }
  | { kind: 'employers'; item?: NameEmployer | undefined }
  | { kind: 'descriptors' };

/** A select's options with "Not set" first, and a stored value the agency's list lacks kept under its own label. */
function withStored(options: Option[], storedId: string | null | undefined, storedLabel: string | null | undefined) {
  const all = [{ id: '', label: 'Not set' }, ...options];
  if (storedId && !options.some((o) => o.id === storedId))
    all.push({ id: storedId, label: storedLabel || 'Not in your agency’s list' });
  return all;
}

/** The server's validation errors by field (the last segment of the property, camel case); the rest are returned. */
export function fieldErrors(e: unknown): { fields: Errors; rest: boolean } {
  if (!(e instanceof ApiProblem) || e.code !== ProblemCodes.validation) return { fields: {}, rest: true };
  const fields: Errors = {};
  for (const [key, messages] of Object.entries(e.problem.errors ?? {})) {
    const field = (key.split('.').pop() ?? key).replace(/^./, (c) => c.toLowerCase());
    fields[field] = messages.join(' ');
  }
  return { fields, rest: Object.keys(fields).length === 0 };
}

const orNull = (text: string) => (text.trim() === '' ? null : text.trim());

/** The values a dialog starts from: the item's, to correct it, or empty to add one. */
function initialValues(editing: Exclude<Editing, { kind: 'descriptors' }>): Values {
  switch (editing.kind) {
    case 'aliases':
      return {
        aliasTypeId: editing.item?.aliasTypeId ?? '',
        lastOrBusinessName: editing.item?.lastOrBusinessName ?? '',
        firstName: editing.item?.firstName ?? '',
        middleName: editing.item?.middleName ?? '',
        fromDate: calendarDate(editing.item?.fromDate) ?? '',
        toDate: calendarDate(editing.item?.toDate) ?? '',
      };
    case 'dates-of-birth':
      return { dateOfBirth: calendarDate(editing.item?.dateOfBirth) ?? '' };
    case 'identifiers':
      return {
        identifierTypeId: editing.item?.identifierTypeId ?? '',
        value: editing.item?.value ?? '',
        issuingAuthority: editing.item?.issuingAuthority ?? '',
      };
    case 'scars-marks-tattoos':
      return {
        typeId: editing.item?.typeId ?? '',
        bodyLocationId: editing.item?.bodyLocationId ?? '',
        description: editing.item?.description ?? '',
      };
    case 'addresses':
      return {
        locationId: editing.item?.locationId ?? '',
        addressTypeId: editing.item?.addressTypeId ?? '',
        fromDate: calendarDate(editing.item?.fromDate) ?? '',
        toDate: calendarDate(editing.item?.toDate) ?? '',
      };
    case 'emails':
      return { address: editing.item?.address ?? '' };
    case 'employers':
      return {
        employerName: editing.item?.employerName ?? '',
        employerNameId: editing.item?.employerNameId ?? '',
        employerRecordNumber: editing.item?.employerRecordNumber ? String(editing.item.employerRecordNumber) : '',
        occupation: editing.item?.occupation ?? '',
        fromDate: calendarDate(editing.item?.fromDate) ?? '',
        toDate: calendarDate(editing.item?.toDate) ?? '',
      };
  }
}

/** A value written as a Social Security number is (NameProfileRules.SocialSecurityNumberShape on the server). */
const socialSecurityShape = /^\s*\d{3}[- ]\d{2}[- ]\d{4}\s*$/;
const socialSecurityMessage =
  'Enter a Social Security number in the name’s SSN field, where it is masked and protected, not as an identifier.';

/** An identifier type the server refuses (NameProfileRules.EnsureNotSocialSecurityTypeAsync): the SSN has its own field. */
export const isSocialSecurityType = (item: { value: string; label: string }) =>
  ['SOC', 'SSN'].includes(item.value.trim().toUpperCase()) || /social security/i.test(item.label);

/**
 * An organization's identifier types (`OrganizationIdentifierTypes` on the server), and the person (NCIC) identifier types
 * of the defaults (its `PersonValues`): the server refuses each kind on the other kind of name (roadmap 1.13, D8,
 * `NameProfileRules.EnsureIdentifierTypeFitsNameAsync`). A type an agency added itself fits either.
 */
const organizationIdentifierValues = new Set(['FEIN', 'STATETAXPAYERID', 'SALESTAXPERMIT', 'BUSINESSLICENCE']);
const personIdentifierValues = new Set([
  'OLN',
  'SOC',
  'SID',
  'FBI',
  'AF',
  'AR',
  'AS',
  'CG',
  'MC',
  'MD',
  'NS',
  'OA',
  'PI',
  'PP',
  'SS',
  'VA',
]);

/** The identifier types the server refuses on a person (`isPerson`) or an organization: the SSN's, and the other kind's. */
export const refusedIdentifierType =
  (isPerson: boolean) =>
  (item: { value: string; label: string }): boolean =>
    isSocialSecurityType(item) ||
    (isPerson ? organizationIdentifierValues : personIdentifierValues).has(item.value.trim().toUpperCase());

/** What the screen checks before sending (the server checks again and decides). */
export function checkItem(kind: ProfileKind, v: Values, today: string, stored?: Values): Errors {
  const errors: Errors = {};
  // A date the row being corrected already holds passes: an agency further east saved it as its today.
  const isFuture = (field: string) => !!v[field] && v[field] > today && v[field] !== stored?.[field];
  const notAfterToday = (field: string, text: string) => {
    if (isFuture(field)) errors[field] = text;
  };
  const range = () => {
    notAfterToday('fromDate', 'The start date cannot be after today.');
    notAfterToday('toDate', 'The end date cannot be after today.');
    if (!errors.toDate && v.fromDate && v.toDate && v.toDate < v.fromDate)
      errors.toDate = 'The end date cannot be before the start date.';
  };
  switch (kind) {
    case 'aliases':
      if (!v.lastOrBusinessName?.trim()) errors.lastOrBusinessName = 'Enter the name.';
      // The dates it was used (roadmap 1.13, D6): asked for an organization's names only, empty for a person's.
      range();
      break;
    case 'dates-of-birth':
      if (!v.dateOfBirth) errors.dateOfBirth = 'Enter a date of birth.';
      else if (isFuture('dateOfBirth')) errors.dateOfBirth = 'A date of birth cannot be after today.';
      else if (v.dateOfBirth <= '1900-01-01') errors.dateOfBirth = 'A date of birth must be after 1900.';
      break;
    case 'identifiers':
      if (!v.identifierTypeId) errors.identifierTypeId = 'Choose the identifier type.';
      if (!v.value?.trim()) errors.value = 'Enter the number.';
      else if (socialSecurityShape.test(v.value)) errors.value = socialSecurityMessage;
      break;
    case 'scars-marks-tattoos':
      if (!v.description?.trim()) errors.description = 'Describe it.';
      break;
    case 'addresses':
      if (!v.locationId) errors.locationId = 'Choose a location.';
      range();
      break;
    case 'emails':
      if (!v.address?.trim()) errors.address = 'Enter the e-mail address.';
      break;
    case 'employers':
      if (!v.employerName?.trim()) errors.employerName = 'Enter the employer.';
      range();
      break;
  }
  return errors;
}

function send(
  nameId: string,
  editing: Exclude<Editing, { kind: 'descriptors' }>,
  v: Values,
  isPerson: boolean,
  review?: Review,
) {
  const itemId = editing.item?.id;
  switch (editing.kind) {
    case 'aliases':
      return saveProfileItem(nameId, 'aliases', itemId, {
        aliasTypeId: v.aliasTypeId || null,
        lastOrBusinessName: (v.lastOrBusinessName ?? '').trim(),
        firstName: orNull(v.firstName ?? ''),
        middleName: orNull(v.middleName ?? ''),
        // An organization's names over time carry the dates each was used (roadmap 1.13, D6): both are sent, so one
        // emptied is cleared. A person's alias sends neither, which keeps any stored dates.
        ...(isPerson ? {} : { fromDate: v.fromDate || null, toDate: v.toDate || null }),
      });
    case 'dates-of-birth':
      return saveProfileItem(nameId, 'dates-of-birth', itemId, { dateOfBirth: v.dateOfBirth ?? '' });
    case 'identifiers':
      return saveProfileItem(nameId, 'identifiers', itemId, {
        identifierTypeId: v.identifierTypeId ?? '',
        value: (v.value ?? '').trim(),
        issuingAuthority: orNull(v.issuingAuthority ?? ''),
        reviewedMatchNameIds: review?.reviewedMatchNameIds ?? null,
        notDuplicateReason: review?.notDuplicateReason ?? null,
      });
    case 'scars-marks-tattoos':
      return saveProfileItem(nameId, 'scars-marks-tattoos', itemId, {
        typeId: v.typeId || null,
        bodyLocationId: v.bodyLocationId || null,
        description: (v.description ?? '').trim(),
      });
    case 'addresses':
      return saveProfileItem(nameId, 'addresses', itemId, {
        locationId: v.locationId ?? '',
        addressTypeId: v.addressTypeId || null,
        fromDate: v.fromDate || null,
        toDate: v.toDate || null,
        // An organization's premises are matched as a create is (roadmap 1.13, D9): the review answers its 409.
        reviewedMatchNameIds: review?.reviewedMatchNameIds ?? null,
        notDuplicateReason: review?.notDuplicateReason ?? null,
      });
    case 'emails':
      return saveProfileItem(nameId, 'emails', itemId, { address: (v.address ?? '').trim() });
    case 'employers':
      return saveProfileItem(nameId, 'employers', itemId, {
        employerName: (v.employerName ?? '').trim(),
        employerNameId: v.employerNameId || null,
        occupation: orNull(v.occupation ?? ''),
        fromDate: v.fromDate || null,
        toDate: v.toDate || null,
      });
  }
}

interface Review {
  reviewedMatchNameIds: string[];
  notDuplicateReason: string | null;
}

export function ItemDialog({
  name,
  editing,
  today,
  settings,
  onActivity,
  onCancel,
  onSaved,
}: {
  name: Name;
  editing: Exclude<Editing, { kind: 'descriptors' }>;
  today: string;
  settings: AgencySettings;
  onActivity: () => void;
  onCancel: () => void;
  /** The profile read back, and the detail's id (an existing one's when the name already had it). */
  onSaved: (profile: NameProfile | null | undefined, itemId: string) => void;
}) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const [values, setValues] = useState<Values>(() => initialValues(editing));
  const [errors, setErrors] = useState<Errors>({});
  const [problem, setProblem] = useState<unknown>();
  const [duplicate, setDuplicate] = useState<DuplicateProblem>();
  const [sending, setSending] = useState(false);
  const isPerson = name.nameType !== 'Business';
  const set = (change: Values) => {
    onActivity();
    setValues((v) => ({ ...v, ...change }));
    // A review was of the value it was asked about: another value is checked afresh.
    setDuplicate(undefined);
  };
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  // The dialog opens to ask for the detail: its first field takes the focus (the dialog pattern, FormDialog).
  useEffect(() => {
    formRef.current?.querySelector<HTMLElement>('input, textarea, button:not([data-info-tip])')?.focus();
  }, []);
  const kind = editing.kind;
  const correcting = editing.item !== undefined;
  const one = kindText[kind].one;

  const save = async (review?: Review) => {
    if (sending) return;
    const found = checkItem(kind, values, today, editing.item ? initialValues(editing) : undefined);
    // A row held from before the rule (roadmap 1.13, D8) keeps its stored type selected, which the server refuses on any
    // correction: say so here, so the user chooses a type that fits or removes the row. A stored Social Security type is
    // left to the server, whose answer names the SSN field.
    const storedType =
      editing.kind === 'identifiers' && editing.item
        ? { value: editing.item.identifierTypeCode ?? '', label: editing.item.identifierTypeLabel ?? '' }
        : undefined;
    if (
      storedType &&
      editing.kind === 'identifiers' &&
      values.identifierTypeId === editing.item?.identifierTypeId &&
      !isSocialSecurityType(storedType) &&
      refusedIdentifierType(isPerson)(storedType)
    )
      found.identifierTypeId = isPerson
        ? 'That type is an organization’s. Choose another type, or remove this identifier.'
        : 'That type is a person’s. Choose an organization’s type, or remove this identifier.';
    setErrors(found);
    if (Object.keys(found).length > 0) {
      focusFirstInvalid();
      return;
    }
    setProblem(undefined);
    setSending(true);
    onActivity();
    try {
      const result = await send(name.id, editing, values, isPerson, review);
      onSaved(result.profile, result.itemId);
    } catch (e) {
      // A SID, an organization's identifier or its premises (roadmap 1.13, D9) may match another name, as a create may.
      const dup = kind === 'identifiers' || kind === 'addresses' ? duplicateProblem(e) : undefined;
      if (dup) {
        setDuplicate(dup);
        return;
      }
      const { fields, rest } = fieldErrors(e);
      setErrors(fields);
      if (rest) setProblem(e);
      else focusFirstInvalid();
    } finally {
      setSending(false);
    }
  };
  const submit = (event: FormEvent) => {
    event.preventDefault();
    void save();
  };
  const duplicatePanel = duplicate && (
    <DuplicateReviewPanel
      problem={duplicate}
      mode="save"
      isSending={sending}
      onOpen={(nameId) => {
        onCancel();
        void navigate({ to: '/names/$nameId', params: { nameId } });
      }}
      onConfirm={(review) => void save(review)}
    />
  );
  const text = (field: string, label: string, more: Partial<Parameters<typeof TextField>[0]> = {}) => (
    <TextField
      label={label}
      value={values[field] ?? ''}
      onChange={(value) => set({ [field]: value })}
      error={errors[field]}
      {...more}
    />
  );
  const dateRange = (fromLabel: string, toLabel: string) => (
    <>
      {text('fromDate', fromLabel, { type: 'date' })}
      {text('toDate', toLabel, { type: 'date', description: 'Leave empty while it is current.' })}
    </>
  );

  return (
    <FormDialog isOpen title={correcting ? `Correct the ${one}` : `Add ${kindText[kind].a}`} onCancel={onCancel}>
      <form ref={formRef} onSubmit={submit} noValidate className={styles.dialogForm}>
        {problem !== undefined && (
          <ProblemMessage error={problem} action={`Could not ${correcting ? 'correct' : 'add'} the ${one}`} />
        )}
        {kind === 'aliases' && (
          <>
            <PicklistSelect
              label="Type"
              type={ProfilePicklists.aliasType}
              value={values.aliasTypeId ?? ''}
              stored={editing.kind === 'aliases' ? editing.item?.aliasTypeLabel : undefined}
              onChange={(aliasTypeId) => set({ aliasTypeId })}
              error={errors.aliasTypeId}
            />
            {text('lastOrBusinessName', isPerson ? 'Last name' : 'Name', {
              isRequired: true,
              maxLength: profileLimits.lastOrBusinessName,
              autoCapitalize: 'words',
              spellCheck: false,
            })}
            {isPerson &&
              text('firstName', 'First name', {
                maxLength: profileLimits.givenName,
                autoCapitalize: 'words',
                spellCheck: false,
              })}
            {isPerson &&
              text('middleName', 'Middle name', {
                maxLength: profileLimits.givenName,
                autoCapitalize: 'words',
                spellCheck: false,
              })}
            {!isPerson && dateRange('Used from', 'Used until')}
          </>
        )}
        {kind === 'dates-of-birth' && text('dateOfBirth', 'Date of birth', { type: 'date', isRequired: true })}
        {kind === 'identifiers' && (
          <>
            <PicklistSelect
              label="Type"
              type={ProfilePicklists.identifierType}
              value={values.identifierTypeId ?? ''}
              stored={editing.kind === 'identifiers' ? editing.item?.identifierTypeLabel : undefined}
              onChange={(identifierTypeId) => set({ identifierTypeId })}
              error={errors.identifierTypeId}
              isRequired
              leaveOut={refusedIdentifierType(isPerson)}
            />
            {text('value', 'Number', {
              isRequired: true,
              mono: true,
              maxLength: profileLimits.identifier,
              autoCapitalize: 'characters',
              spellCheck: false,
              description:
                'A Social Security number goes in the name’s own SSN field, where it is masked and protected.',
            })}
            {text('issuingAuthority', 'Issued by', {
              ...typedAsName,
              maxLength: profileLimits.issuingAuthority,
              description: 'The state, country or agency.',
            })}
            {duplicatePanel}
          </>
        )}
        {kind === 'scars-marks-tattoos' && (
          <>
            <PicklistSelect
              label="Type"
              type={ProfilePicklists.smtType}
              value={values.typeId ?? ''}
              stored={editing.kind === 'scars-marks-tattoos' ? editing.item?.typeLabel : undefined}
              onChange={(typeId) => set({ typeId })}
              error={errors.typeId}
            />
            <PicklistSelect
              label="Body location"
              type={ProfilePicklists.smtLocation}
              value={values.bodyLocationId ?? ''}
              stored={editing.kind === 'scars-marks-tattoos' ? editing.item?.bodyLocationLabel : undefined}
              onChange={(bodyLocationId) => set({ bodyLocationId })}
              error={errors.bodyLocationId}
            />
            {text('description', 'Description', {
              isRequired: true,
              multiline: true,
              rows: 2,
              maxLength: profileLimits.smtDescription,
              description:
                'For example: eagle with banner reading MOM. Type and body location codes come from the NCIC Code Manual; an administrator loads them under Picklists.',
            })}
          </>
        )}
        {kind === 'addresses' && (
          <>
            <LocationPicker
              id="name-detail-address-location"
              label="Address"
              value={values.locationId || null}
              onChange={(locationId) => set({ locationId: locationId ?? '' })}
              canRead={hasPermission(user, Permissions.locationRead)}
              canCreate={
                hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead)
              }
              canReadPicklists={hasPermission(user, Permissions.picklistRead)}
              agencyState={settings.state}
              error={errors.locationId}
            />
            <PicklistSelect
              label="Type"
              type={ProfilePicklists.addressType}
              value={values.addressTypeId ?? ''}
              stored={editing.kind === 'addresses' ? editing.item?.addressTypeLabel : undefined}
              onChange={(addressTypeId) => set({ addressTypeId })}
              error={errors.addressTypeId}
            />
            {dateRange('Lived or used there from', 'Until')}
            {duplicatePanel}
          </>
        )}
        {kind === 'emails' &&
          text('address', 'E-mail address', {
            type: 'email',
            isRequired: true,
            maxLength: profileLimits.email,
            spellCheck: false,
          })}
        {kind === 'employers' && (
          <>
            {text('employerName', 'Employer', {
              ...typedAsName,
              isRequired: true,
              maxLength: profileLimits.employerName,
              description: values.employerNameId
                ? 'Linked to a business in the name index. Changing the name here keeps the link.'
                : 'Type the employer, or link a business in the name index below.',
            })}
            {values.employerNameId ? (
              <p className={styles.chosenLine}>
                <span>
                  Linked business
                  {values.employerRecordNumber && `: No. ${values.employerRecordNumber}`}
                </span>
                <Button variant="quiet" onPress={() => set({ employerNameId: '', employerRecordNumber: '' })}>
                  Unlink the business
                </Button>
              </p>
            ) : (
              <BusinessPicker
                id="name-detail-employer-business"
                label="Link a business"
                excludeId={name.id}
                onChoose={(b) =>
                  set({ employerNameId: b.id, employerRecordNumber: String(b.recordNumber), employerName: b.name })
                }
              />
            )}
            {errors.employerNameId && <p className={styles.fieldError}>{errors.employerNameId}</p>}
            {text('occupation', 'Occupation', { maxLength: profileLimits.occupation })}
            {dateRange('Employed from', 'Until')}
          </>
        )}
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            {sending ? 'Saving…' : correcting ? 'Save correction' : `Add ${one}`}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

function PicklistSelect({
  label,
  type,
  value,
  stored,
  onChange,
  error,
  isRequired,
  leaveOut,
}: {
  label: string;
  type: string;
  value: string;
  /** Items the server refuses here, left out of the choices (a stored one stays shown; the dialog says if it is refused). */
  leaveOut?: (item: { value: string; label: string }) => boolean;
  /** The stored value's label, kept as an option when the agency's list lacks it. */
  stored?: string | null | undefined;
  onChange: (id: string) => void;
  error?: string | undefined;
  isRequired?: boolean;
}) {
  const { data, error: readError } = useQuery(picklistQuery(type));
  const options: Option[] = (data ?? []).filter((i) => !leaveOut?.(i)).map((i) => ({ id: i.id, label: i.label }));
  return (
    <SelectField
      label={label}
      isRequired={isRequired}
      placeholder="Choose…"
      options={withStored(options, value, stored)}
      selectedKey={value}
      onSelectionChange={onChange}
      error={error ?? (readError ? 'Could not load this list.' : undefined)}
    />
  );
}

export function DescriptionDialog({
  nameId,
  today,
  onCancel,
  onRecorded,
  onActivity,
}: {
  nameId: string;
  today: string;
  onCancel: () => void;
  /** `changed` false when the description was already in effect on that date (nothing recorded). */
  onRecorded: (profile: NameProfile | null | undefined, changed: boolean) => Promise<void>;
  onActivity: () => void;
}) {
  const [values, setValues] = useState<Values>({ effectiveDate: today });
  const [errors, setErrors] = useState<Errors>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  const set = (change: Values) => {
    onActivity();
    setValues((v) => ({ ...v, ...change }));
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const { found, body } = checkDescription(values, today);
    setErrors(found);
    if (Object.keys(found).length > 0 || !body) {
      focusFirstInvalid();
      return;
    }
    setProblem(undefined);
    setSending(true);
    onActivity();
    try {
      const result = await recordDescriptors(nameId, body);
      await onRecorded(result.profile, Boolean(result.entryId));
    } catch (e) {
      const { fields, rest } = fieldErrors(e);
      setErrors(fields);
      if (rest) setProblem(e);
      else focusFirstInvalid();
    } finally {
      setSending(false);
    }
  };
  const number = (field: string, label: string, error = errors[field]) => (
    <TextField
      label={label}
      inputMode="numeric"
      maxLength={4}
      value={values[field] ?? ''}
      onChange={(value) => set({ [field]: value })}
      error={error}
    />
  );

  return (
    <FormDialog isOpen title="Record a description" onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not record the description" />}
        {errors.description && problem === undefined && (
          <p className={styles.fieldError} role="alert">
            {errors.description}
          </p>
        )}
        <p className={styles.muted}>
          Fields left empty keep the description in effect on that date. An earlier date is kept in the history without
          replacing the current description.
        </p>
        <TextField
          label="As of"
          type="date"
          isRequired
          value={values.effectiveDate ?? ''}
          onChange={(effectiveDate) => set({ effectiveDate })}
          error={errors.effectiveDate}
          // The dialog opens to ask for the description; the date comes first.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
        />
        <HeightField
          value={values.height ?? ''}
          onChange={(height) => set({ height })}
          error={errors.height ?? errors.heightInches}
        />
        {number('weightLbs', 'Weight (lb)')}
        <DescriptorSelect
          label="Hair"
          type={NamePicklists.hairColor}
          value={values.hairColorId ?? ''}
          onChange={(hairColorId) => set({ hairColorId })}
          error={errors.hairColorId}
        />
        <DescriptorSelect
          label="Eyes"
          type={NamePicklists.eyeColor}
          value={values.eyeColorId ?? ''}
          onChange={(eyeColorId) => set({ eyeColorId })}
          error={errors.eyeColorId}
        />
        <DescriptorSelect
          label="Skin tone"
          type={NamePicklists.skinTone}
          value={values.skinToneId ?? ''}
          onChange={(skinToneId) => set({ skinToneId })}
          error={errors.skinToneId}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            {sending ? 'Recording…' : 'Record description'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

function DescriptorSelect(props: {
  label: string;
  type: string;
  value: string;
  onChange: (id: string) => void;
  error?: string | undefined;
}) {
  return <PicklistSelect {...props} />;
}

const wholeNumber = (text: string | undefined) => (text && /^\d+$/.test(text.trim()) ? Number(text.trim()) : undefined);

/** Checks a description before sending and builds its request (the server checks again). */
export function checkDescription(v: Values, today: string) {
  const found: Errors = {};
  if (!v.effectiveDate) found.effectiveDate = 'Enter the date of the description.';
  else if (v.effectiveDate > today) found.effectiveDate = 'A description cannot take effect after today.';
  if (v.weightLbs?.trim() && wholeNumber(v.weightLbs) === undefined) found.weightLbs = 'Enter a whole number.';
  const heightProblem = heightError(v.height ?? '');
  if (heightProblem) found.height = heightProblem;
  const height = heightInches(v.height ?? '') ?? undefined;
  const weight = wholeNumber(v.weightLbs);
  if (weight !== undefined && (weight < 1 || weight > 1000)) found.weightLbs = 'Weight must be between 1 and 1000 lb.';
  const any = height !== undefined || weight !== undefined || v.hairColorId || v.eyeColorId || v.skinToneId;
  if (!any && Object.keys(found).length === 0) found.description = 'Enter at least one part of the description.';
  if (Object.keys(found).length > 0) return { found, body: undefined };
  return {
    found,
    body: {
      effectiveDate: v.effectiveDate ?? '',
      heightInches: height ?? null,
      weightLbs: weight ?? null,
      hairColorId: v.hairColorId || null,
      eyeColorId: v.eyeColorId || null,
      skinToneId: v.skinToneId || null,
    },
  };
}
