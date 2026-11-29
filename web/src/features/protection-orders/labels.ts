// Words for the protection order's fixed lists (Modules.Records.Domain/ProtectionOrders), as the API names them
// (strings, ProtectionOrderApiEndpoints.AddJsonConverters). The status sentence the server writes is the authority on
// whether an order is in effect; these only name a value. A value the server adds before this file knows it is shown
// as the server spells it, never dropped.
import type { components } from '../../api/schema.gen';

type Schemas = components['schemas'];

export type OrderStatus = Schemas['ProtectionOrderStatus'];
export type ServiceState = Schemas['ProtectionOrderServiceState'];
export type StatusFilter = Schemas['ProtectionOrderStatusFilter'];
export type OrderSource = Schemas['ProtectionOrderSource'];

const label =
  <T extends string>(words: Record<T, string>) =>
  (value: T | null | undefined) =>
    value === null || value === undefined ? '' : (words[value] ?? value);

/** ProtectionOrderStatus (D2): what this agency's records say about today. */
export const statusLabel = label<OrderStatus>({
  InEffect: 'In effect',
  ExpiresToday: 'Expires today',
  ExpiryNotRecorded: 'Expiry not recorded',
  NotYetInEffect: 'Not yet in effect',
  PastStatedExpiry: 'Past stated expiry',
  Expired: 'Expired',
  Terminated: 'Terminated',
});

/** How a status reads at a glance: in force (in effect, expires today, expiry not recorded, past a movable expiry), not yet, or ended. */
export function statusTone(status: OrderStatus, inForce: boolean): 'inForce' | 'pending' | 'ended' {
  if (inForce) return 'inForce';
  return status === 'NotYetInEffect' ? 'pending' : 'ended';
}

/** The list's status filters (ProtectionOrderStatusFilter), in the order the filter offers them. */
export const statusFilters: { id: StatusFilter; label: string }[] = [
  { id: 'InForce', label: 'In force' },
  { id: 'ExpiringSoon', label: 'Expiring soon' },
  { id: 'InEffect', label: 'In effect' },
  { id: 'ExpiresToday', label: 'Expires today' },
  { id: 'ExpiryNotRecorded', label: 'Expiry not recorded' },
  { id: 'PastStatedExpiry', label: 'Past stated expiry' },
  { id: 'NotYetInEffect', label: 'Not yet in effect' },
  { id: 'Expired', label: 'Expired' },
  { id: 'Terminated', label: 'Terminated' },
];

/** ProtectionOrderServiceState (D16), by this agency's records. */
export const serviceLabel = label<ServiceState>({
  Served: 'Served',
  NotServed: 'Attempted, not served',
  ModificationNotServed: 'Latest modification not served',
  NoServiceRecorded: 'No service recorded',
});

/** ProtectionOrderSource (D21): who the agency received it from. */
export const sourceLabel = label<OrderSource>({
  CourtOrClerk: 'Court or clerk',
  Magistrate: 'Magistrate',
  ProtectedPerson: 'Protected person',
  OtherAgency: 'Another agency',
  State: 'State',
  Other: 'Other',
});

export const sources: OrderSource[] = [
  'CourtOrClerk',
  'Magistrate',
  'ProtectedPerson',
  'OtherAgency',
  'State',
  'Other',
];

export const roleLabel = label<Schemas['ProtectionOrderPartyRole']>({
  Restrained: 'Restrained person',
  Protected: 'Protected person',
});

export const placeKindLabel = label<Schemas['ProtectionOrderPlaceKind']>({
  Residence: 'Residence',
  WorkplaceOrBusiness: 'Workplace or business',
  ChildCareFacility: 'Child-care facility',
  School: 'School',
  Other: 'Other place',
});

export const appliesToLabel = label<Schemas['ConditionAppliesTo']>({
  RestrainedPerson: 'Restrained person',
  AllParties: 'All parties',
  ProtectedPerson: 'Protected person',
});

export const bradyLabel = label<Schemas['BradyIndicator']>({
  NotDetermined: 'Not determined',
  Yes: 'Yes',
  No: 'No',
  Unknown: 'Unknown',
});

export const distanceUnitLabel = label<NonNullable<Schemas['DistanceUnit']>>({
  Feet: 'feet',
  Yards: 'yards',
  Miles: 'miles',
});

export const outcomeLabel = label<Schemas['ProtectionOrderServiceOutcome']>({
  Served: 'Served',
  NotServed: 'Attempted, not served',
});

export const expiryReasonLabel = label<Schemas['ProtectionOrderExpiryChangeReason']>({
  CourtExtended: 'Extended by the court',
  ReleasedFromConfinement: 'Released from confinement',
  CourtSetDate: 'Date set by the court',
  Correction: 'Correction',
  Other: 'Other',
});

export const custodyKindLabel = label<Schemas['ProtectionOrderCustodyKind']>({
  Confined: 'Confined',
  Released: 'Released',
});

export const terminationKindLabel = label<Schemas['ProtectionOrderTerminationKind']>({
  Vacated: 'Vacated',
  Dismissed: 'Dismissed',
  Rescinded: 'Rescinded',
  Superseded: 'Superseded',
  Other: 'Ended otherwise',
});

/** The words before the other order's number, from this order's side: an incoming link reads the other way round. */
export const relationLabel = (kind: Schemas['ProtectionOrderRelationKind'], incoming: boolean) =>
  ({
    PartlySupersededBy: incoming ? 'Partly supersedes' : 'Partly superseded by',
    Supersedes: incoming ? 'Superseded by' : 'Supersedes',
    OtherSideOf: 'The other side of',
    Related: 'Related to',
  })[kind] ?? kind;

/** How the order states its end: a date (and a time on the order, shown, never applied), none, or not stated. */
export function expiryText(kind: Schemas['ProtectionOrderExpiryKind'], on: string | null, at: string | null): string {
  if (kind === 'NonExpiring') return 'Does not expire';
  if (kind === 'NotStated' || !on) return 'Not stated on the order';
  return at ? `${on} at ${at.slice(0, 5)} (as on the order)` : on;
}
