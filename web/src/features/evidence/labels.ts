// Words for the evidence module's codes (roadmap 1.11). The server sends its enumerations as strings
// (EvidenceApiEndpoints.AddJsonConverters) and its fixed retention classes as codes (EvidenceRetentionClasses); the agency's
// picklist codes (category, packaging, purpose, party) are labelled from the picklists, never here.
import type { components } from '../../api/schema.gen';

export type EvidenceStatus = components['schemas']['EvidenceStatus'];
export type CustodyKind = components['schemas']['EvidenceCustodyKind'];
export type CustodyReason = components['schemas']['EvidenceCustodyReason'];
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
