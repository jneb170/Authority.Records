// Words for the evidence module's codes (roadmap 1.11). The server sends its enumerations as strings
// (EvidenceApiEndpoints.AddJsonConverters) and its fixed retention classes as codes (EvidenceRetentionClasses); the agency's
// picklist codes (category, packaging, purpose, party) are labelled from the picklists, never here.
import type { components } from '../../api/schema.gen';

export type EvidenceStatus = NonNullable<components['schemas']['EvidenceStatus']>;
export type CustodyKind = components['schemas']['EvidenceCustodyKind'];
export type CustodyReason = NonNullable<components['schemas']['EvidenceCustodyReason']>;
export type SeizureBasis = NonNullable<components['schemas']['EvidenceSeizureBasis']>;

export const statusLabels: Record<EvidenceStatus, string> = {
  Submitted: 'Submitted',
  InStorage: 'In storage',
  InTransit: 'On its way',
  CheckedOut: 'Checked out',
  Missing: 'Missing',
  Disposed: 'Disposed of',
};

export const statuses = Object.keys(statusLabels) as EvidenceStatus[];

export const reasonLabels: Record<CustodyReason, string> = {
  Evidence: 'Evidence',
  FoundProperty: 'Found property',
  Safekeeping: 'Safekeeping',
  ForDestruction: 'For destruction',
};

export const reasons = Object.keys(reasonLabels) as CustodyReason[];

/** EvidenceRetentionClasses.Label: the fixed classes, in the server's words. */
const classLabels: Record<string, string> = {
  General: 'General evidence',
  Firearm: 'Firearms',
  Weapon: 'Other weapons',
  Contraband: 'Contraband (prohibited items)',
  Drugs: 'Drugs',
  Currency: 'Currency',
  Biological: 'Biological evidence',
  SexualAssaultKit: 'Sexual assault kits',
  DigitalMedia: 'Digital media',
};

export const classLabel = (code: string) => classLabels[code] ?? code;

/**
 * The seizure bases, offered only where the agency's state records them (`evidenceSeizureBases` in the agency's settings, from
 * its state profile): no statute is cited here, so the words fit any state that comes to record them.
 */
export const seizureBasisLabels: Record<SeizureBasis, string> = {
  WeaponOffense: 'An offense involving a weapon',
  EmergencyDetention: 'An emergency mental-health detention',
  Other: 'Another lawful basis',
};

/** How each custody act reads in the chain. */
export const kindLabels: Record<CustodyKind, string> = {
  Submitted: 'Submitted',
  WitnessConfirmed: 'Witness confirmed',
  Accepted: 'Accepted into storage',
  Rejected: 'Rejected',
  Resubmitted: 'Submitted again',
  Moved: 'Moved',
  CheckedOut: 'Checked out',
  HandedOver: 'Handed over',
  Received: 'Received',
  Withdrawn: 'Hand-off withdrawn',
  ReturnedFromParty: 'Returned from an outside party',
  CheckedIn: 'Checked in',
  CheckoutExtended: 'Checkout extended',
  Recounted: 'Recounted',
  Resealed: 'Repackaged or resealed',
  ReclassifyRequested: 'Reclassification asked',
  ReclassifyConfirmed: 'Reclassification confirmed',
  ReclassifyRefused: 'Reclassification declined',
  ReportedMissing: 'Reported missing',
  MissingConfirmed: 'Missing confirmed',
  Found: 'Found',
  Corrected: 'Correction',
  ReleasedToOwner: 'Returned to its owner',
  Destroyed: 'Destroyed',
  Sold: 'Sold',
  Delivered: 'Delivered for disposition',
  Converted: 'Converted to agency use',
  TransferredPermanently: 'Transferred for good',
  KeptByParty: 'Kept by an outside party',
  WrittenOff: 'Written off',
  Retained: 'Kept until a later day',
};

/** The units a gross weight is given in (EvidenceWeightUnits). */
export const weightUnits = [
  { id: 'g', label: 'grams (g)' },
  { id: 'kg', label: 'kilograms (kg)' },
  { id: 'oz', label: 'ounces (oz)' },
  { id: 'lb', label: 'pounds (lb)' },
];

/** The report types an item is taken in from. */
export const ownerTypeLabels: Record<string, string> = {
  Incident: 'Incident',
  Arrest: 'Arrest',
  Citation: 'Citation',
};

/** EvidenceLocationKind, which the API sends as its number. */
export const locationKindLabels = [
  'Facility',
  'Room',
  'Vault',
  'Locker',
  'Shelf',
  'Bin',
  'Refrigerator',
  'Freezer',
  'Vehicle lot',
  'Other',
] as const;

/** The one kind that has an address. */
export const facilityKind = 0;

/** The fixed retention classes a reclassification may name (EvidenceRetentionClasses.All). */
export const retentionClasses = Object.entries(classLabels).map(([id, label]) => ({ id, label }));

export type InventoryKind = components['schemas']['EvidenceInventoryKind'];
export type InventoryStatus = components['schemas']['EvidenceInventoryStatus'];
export type InventoryResult = components['schemas']['EvidenceInventoryResult'];
export type InventoryShow = components['schemas']['EvidenceInventoryShow'];

export const inventoryKindLabels: Record<InventoryKind, string> = { Inventory: 'Inventory', Audit: 'Audit' };

export const inventoryStatusLabels: Record<InventoryStatus, string> = {
  Open: 'Open',
  Completed: 'Completed',
  Cancelled: 'Cancelled',
};

/** What a count says of a tag: as last scanned, or as the completion left it. */
export const inventoryResultLabels: Record<InventoryResult, string> = {
  Expected: 'Still to find',
  Found: 'Found',
  FoundElsewhere: 'Found elsewhere',
  Unexpected: 'Unexpected',
  UnknownTag: 'Unknown tag',
  MovedDuringCount: 'Moved during the count',
  Missing: 'Missing',
};

/** Which of a count's tags its page lists. */
export const inventoryShowLabels: Record<InventoryShow, string> = {
  Discrepancies: 'Discrepancies',
  StillToFind: 'Still to find',
  MovedDuringCount: 'Moved during the count',
  Found: 'Found',
  All: 'All tags',
};

export type DispositionKind = components['schemas']['EvidenceDispositionKind'];
export type DispositionStatus = components['schemas']['EvidenceDispositionStatus'];
export type DispositionItemState = components['schemas']['EvidenceDispositionItemState'];
export type SignOffKind = components['schemas']['EvidenceSignOffKind'];
export type HoldReason = components['schemas']['EvidenceHoldReason'];
export type HoldReleaseKind = NonNullable<components['schemas']['EvidenceHoldReleaseKind']>;
export type ReleaseGround = NonNullable<components['schemas']['EvidenceReleaseGround']>;
export type OwnerNotice = NonNullable<components['schemas']['EvidenceOwnerNotice']>;
export type Attestation = components['schemas']['EvidenceAttestation'];
export type Identification = NonNullable<components['schemas']['EvidenceIdentification']>;

/** What a request asks for. */
export const dispositionKindLabels: Record<DispositionKind, string> = {
  ReturnToOwner: 'Return to its owner',
  Destroy: 'Destroy',
  Sale: 'Sell',
  DeliverForDisposition: 'Deliver for disposition',
  ConvertToAgencyUse: 'Convert to agency use',
  TransferPermanently: 'Transfer for good',
  KeptByParty: 'Kept by the party that has it',
  WriteOff: 'Write off as missing',
  Retain: 'Keep until a later day',
};

export const dispositionStatusLabels: Record<DispositionStatus, string> = {
  Requested: 'Waiting for approval',
  Approved: 'Approved',
  Denied: 'Denied',
  Cancelled: 'Cancelled',
  Completed: 'Completed',
};

/** Where an item stands on a request. */
export const dispositionItemLabels: Record<DispositionItemState, string> = {
  Open: 'Open',
  Removed: 'Taken off',
  Denied: 'Denied',
  Cancelled: 'Cancelled',
  CarriedOut: 'Carried out',
};

export const signOffLabels: Record<SignOffKind, string> = {
  CaseOfficer: 'Case officer',
  Prosecutor: 'Prosecutor',
};

/** Why evidence is held. The first four are placed by someone; the rest the records give. */
export const holdReasonLabels: Record<HoldReason, string> = {
  CourtOrder: 'Court order',
  LegalHold: 'Legal hold',
  Prosecutor: 'Prosecutor’s request',
  Other: 'Another reason',
  ReportOpen: 'The report is still open',
  ReportVoided: 'The report was voided',
  CaseOpen: 'The case is still open',
  ProsecutionPending: 'The prosecution is not over',
};

/** The reasons someone may place a hold for (EvidenceHoldRules.IsPlaceable). */
export const placeableReasons = ['CourtOrder', 'LegalHold', 'Prosecutor', 'Other'] as const satisfies HoldReason[];

/** What an item is still waiting for before it can be approved or carried out, by the server's rule codes. */
const blockerLabels: Record<string, string> = {
  'evidence.on-hold': 'It is on hold.',
  'evidence.not-eligible': 'It has not been kept as long as it must be.',
  'evidence.state': 'Where it is now, or what the law asks for, does not allow it yet.',
  'evidence.sign-off-required': 'A sign-off is missing.',
  'evidence.separation-of-duties': 'Someone else must do this part.',
  'evidence.unlawful-return': 'The law does not let it go back this way.',
  'evidence.disposition.order': 'The court order named does not allow it.',
  'evidence.disposition.review-day': 'Its day to be looked at again has passed.',
  'evidence.disposition.recipient': 'Whom it goes back to is no longer in the name index. Change the request.',
  'evidence.disposition.not-approved': 'Its approval no longer counts.',
};

export const blockerText = (code: string) => blockerLabels[code] ?? `Something stands in its way (${code}).`;

/** The grounds on which evidence the state's law keeps may go: the server's refusals carry the citations, never the screen. */
export const groundLabels: Record<ReleaseGround, string> = {
  LimitationExpired: 'The years the law gives and the limitation period have run',
  SentenceServed: 'Every sentence is served and nobody is still sought',
  SpecimenNoCharge: 'Blood or urine: no charge, or dismissed without prejudice',
  SpecimenSentenceServed: 'Blood or urine: the sentence or supervision is over',
  SpecimenAcquitted: 'Blood or urine: acquitted, or dismissed with prejudice',
  NotKept: 'The law does not have it kept',
};

export const ownerNoticeLabels: Record<OwnerNotice, string> = {
  CertifiedMail: 'By certified mail',
  Newspaper: 'Published in a newspaper',
  AgencyWebsites: 'Posted on the agency’s website and social media',
  AtRelease: 'Given to the person at their release',
  OwnerUnknownLowValue: 'None: the owner is unknown and it is worth little',
};

/** What whoever carries it out confirms (EvidenceAttestations.Asks, as a statement). */
export const attestationLabels: Record<Attestation, string> = {
  NoObjectionReceived: 'No written objection to the destruction came in the time the law gives for one',
  SoldToLicensedDealer: 'A federally licensed firearms dealer bought the weapon',
  SoldByLicensedDealer: 'A federally licensed firearms dealer sold the firearm',
  NotClaimed: 'Nobody claimed the property in the time the notice to its owner gave',
  StolenCheckMade: 'A stolen check was made, and nothing in it stops the return',
  RecipientMayPossessWeapon: 'A check shows that whoever it goes back to may lawfully possess the weapon',
};

export const identificationLabels: Record<Identification, string> = {
  DriverLicense: 'Driver license',
  StateIdentificationCard: 'State identification card',
  Passport: 'Passport',
  MilitaryIdentification: 'Military identification',
  TribalIdentification: 'Tribal identification',
  ForeignIdentification: 'Foreign identification',
  OtherPhotoIdentification: 'Other photo identification',
};

/** One of the agency's retention rules (`Intake:n`, `ReportClosed:n` or `OnSignOff`), in words. */
export function retentionRuleText(rule: string): string {
  const [from, days] = rule.split(':');
  const count = Number(days);
  const kept = `${count.toLocaleString('en-US')} ${count === 1 ? 'day' : 'days'}`;
  if (from === 'Intake' && count === 0) return 'No time: it may go from the day it is taken in';
  if (from === 'Intake' && days) return `${kept} from its intake`;
  if (from === 'ReportClosed' && days)
    return `${kept} from the close of its report, its case or the prosecution, whichever ends last`;
  if (from === 'OnSignOff') return 'Until the case officer and the prosecutor sign it off';
  return rule;
}
