// Words for the warrant's fixed lists (Modules.Records.Domain/Warrants), as the API names them (strings,
// WarrantApiEndpoints). The status sentence the server writes is the authority on what a warrant means today; these
// only name a value. A value the server adds before this file knows it is shown as the server spells it, never dropped.
// No label names a state's system or statute: the server's sentence names TCIC through the state profile where it
// applies, so an agency elsewhere never reads it here (Documents/specs/1.16-warrants.md, D4 and D19).
import type { components } from '../../api/schema.gen';

type Schemas = components['schemas'];

export type WarrantStatus = Schemas['WarrantStatus'];
export type StatusKind = Schemas['WarrantStatusKind'];
export type WarrantSource = Schemas['WarrantSource'];
export type StateFileOwner = NonNullable<Schemas['WarrantStateFileOwner']>;
export type StateFileKind = Schemas['WarrantStateFileEntryKind'];
export type ServiceMethod = Schemas['WarrantServiceMethod'];
export type ConfirmedWith = Schemas['WarrantConfirmedWith'];
export type ConfirmationOutcome = Schemas['WarrantConfirmationOutcome'];
export type ValidationContact = Schemas['WarrantValidationContact'];
export type ValidationOutcome = Schemas['WarrantValidationOutcome'];
export type BondKind = Schemas['WarrantBondKind'];
export type Level = Schemas['WarrantLevel'];
export type Extradition = Schemas['ExtraditionLimit'];
export type CancelReason = NonNullable<Schemas['WarrantCancelReason']>;

const label =
  <T extends string>(words: Record<T, string>) =>
  (value: T | null | undefined) =>
    value === null || value === undefined ? '' : (words[value] ?? value);

/** WarrantStatus (D5): stored, and changed only by recorded entries. */
export const statusLabel = label<WarrantStatus>({
  Active: 'Active',
  Served: 'Served',
  Recalled: 'Recalled',
  Quashed: 'Quashed',
  Expired: 'Expired',
  ReturnedUnserved: 'Returned unserved',
  Superseded: 'Superseded',
  Cancelled: 'Cancelled',
});

export const statuses: WarrantStatus[] = [
  'Active',
  'Served',
  'Recalled',
  'Quashed',
  'Expired',
  'ReturnedUnserved',
  'Superseded',
  'Cancelled',
];

/** The closing entries (D5), in the order the dialog offers them. */
export const closingKinds: StatusKind[] = [
  'Recalled',
  'Quashed',
  'Expired',
  'ReturnedUnserved',
  'Superseded',
  'Cancelled',
];

export const closingLabel = label<StatusKind>({
  Recalled: 'Recalled by the court',
  Quashed: 'Quashed',
  Expired: 'Expired',
  ReturnedUnserved: 'Returned to the court unserved',
  Superseded: 'Superseded by a later warrant',
  Cancelled: 'Cancelled (entered in error or a duplicate)',
});

/** WarrantSource: when and from whom the agency learned of a closing. */
export const sourceLabel = label<WarrantSource>({
  Court: 'The court',
  Clerk: "The court's clerk",
  Prosecutor: 'The prosecutor',
  Magistrate: 'A magistrate',
  OtherAgency: 'Another agency',
  State: 'The state',
  Other: 'Other',
});

export const sources: WarrantSource[] = ['Court', 'Clerk', 'Prosecutor', 'Magistrate', 'OtherAgency', 'State', 'Other'];

export const cancelReasonLabel = label<CancelReason>({
  EnteredInError: 'Entered in error',
  Duplicate: 'A duplicate',
});

/** WarrantStateFileOwner (D32): who enters the warrant in the state file. */
export const ownerLabel = label<StateFileOwner>({
  ThisAgency: 'This agency',
  OtherAgency: 'Another agency',
  NotEntered: 'Not entered (kept locally only)',
});

export const owners: StateFileOwner[] = ['ThisAgency', 'OtherAgency', 'NotEntered'];

/** The hand-kept state file entries (D19): what a terminal operator did. Nothing is sent from here. */
export const stateFileKindLabel = label<StateFileKind>({
  Entered: 'Entered',
  Modified: 'Modified',
  Located: 'Located',
  Cleared: 'Cleared',
  Cancelled: 'Cancelled',
  Purged: 'Purged',
});

export const stateFileKinds: StateFileKind[] = ['Entered', 'Modified', 'Located', 'Cleared', 'Cancelled', 'Purged'];

/** WarrantServiceMethod (D15). */
export const methodLabel = label<ServiceMethod>({
  Arrested: 'Arrested (a finalized arrest)',
  ServedInCustody: 'Served in custody',
  Surrendered: 'Surrendered',
  Other: 'Other',
});

export const methods: ServiceMethod[] = ['Arrested', 'ServedInCustody', 'Surrendered', 'Other'];

/** WarrantConfirmedWith (D31). The state file is named generically; the reader's state names it. */
export const confirmedWithLabel = label<ConfirmedWith>({
  Court: 'The court',
  Clerk: "The court's clerk",
  DispatchOrRecords: 'Dispatch or the records unit',
  StateFile: 'The state file or NCIC',
  Other: 'Other',
});

export const confirmedWith: ConfirmedWith[] = ['Court', 'Clerk', 'DispatchOrRecords', 'StateFile', 'Other'];

export const confirmationOutcomeLabel = label<ConfirmationOutcome>({
  Confirmed: 'Confirmed',
  NotConfirmed: 'Not confirmed',
  NoAnswer: 'No answer',
});

export const confirmationOutcomes: ConfirmationOutcome[] = ['Confirmed', 'NotConfirmed', 'NoAnswer'];

export const validationContactLabel = label<ValidationContact>({
  Court: 'The court',
  Clerk: "The court's clerk",
  Prosecutor: 'The prosecutor',
  Other: 'Other',
});

export const validationContacts: ValidationContact[] = ['Court', 'Clerk', 'Prosecutor', 'Other'];

export const validationOutcomeLabel = label<ValidationOutcome>({
  StillValid: 'Still valid',
  NoLongerValid: 'No longer valid',
});

export const bondKindLabel = label<BondKind>({
  NotStated: 'Not stated',
  NoBond: 'No bond',
  Amount: 'An amount',
});

export const levelLabel = label<Level>({ Felony: 'Felony', Misdemeanor: 'Misdemeanor' });

/**
 * The attention codes (WarrantAttention, WarrantDtos.cs), the most urgent first as the server orders them. The words
 * are short: the warrant's status sentence says the rest.
 */
export const attentionLabel = (code: string): string =>
  ({
    'found-no-longer-valid': 'Found no longer valid',
    'not-confirmed': 'Not confirmed',
    'served-after-recall': 'Served after a recall',
    'service-needs-review': 'Service needs review',
    'subject-deceased': 'Subject deceased',
    located: 'Located, held for pickup',
    'state-clear-pending': 'State file clear pending',
    'past-stated-expiry': 'Past stated expiry',
    'validation-overdue': 'Validation overdue',
    'check-pending': 'Entry not checked',
    'ask-unseal': 'Served: unseal?',
  })[code] ?? code;

/** The codes that warn an officer off acting on a warrant: shown in the alert style. */
export const alertCodes: ReadonlySet<string> = new Set([
  'found-no-longer-valid',
  'not-confirmed',
  'served-after-recall',
]);

/** How a status reads at a glance: active, or no longer active. The text carries the meaning; the colour repeats it. */
export const statusTone = (status: WarrantStatus): 'active' | 'ended' => (status === 'Active' ? 'active' : 'ended');

/** "$1,500.00 cash or surety" from the bond. */
export function bondText(bond: Schemas['WarrantBondDto'] | null | undefined): string {
  if (!bond) return '';
  if (bond.kind === 'NoBond') return 'No bond';
  if (bond.kind !== 'Amount' || bond.amount === null) return 'Not stated on the warrant';
  const amount = bond.amount.toLocaleString('en-US', { style: 'currency', currency: 'USD' });
  return bond.bondTypeLabel ? `${amount} ${bond.bondTypeLabel.toLowerCase()}` : amount;
}

/** A caution as a short badge: the NCIC code before its words, where it is one. */
export function cautionText(c: Schemas['WarrantCautionDto']): string {
  const words = c.label ?? 'Caution not found';
  return c.isNcicCode && c.value ? `${words} (CMC ${c.value})` : words;
}
