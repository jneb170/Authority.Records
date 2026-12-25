// How the vehicle screens name a vehicle, a plate, a person link and a report. Pure, so the list, the vehicle page and
// the incident's panel say the same thing. Labels come from the server (the viewer's agency's picklists, then the NIEM
// table, then the code, D3); a fixed value the server labels nowhere falls back to its own words here.

type Described = {
  modelYear?: number | null;
  makeLabel?: string | null;
  makeCode?: string | null;
  model?: string | null;
};

/** NCIC's note to whoever looks a make up, "FORD (ALSO SEE ENGLISH FRENCH GERMAN AND ITALIAN FORD)", is not part of its name. */
const makeName = (label: string) => label.replace(/\s*\((?:also )?see [^)]*\)$/i, '');

/** "2019 Toyota Camry", "Toyota", or "Vehicle" when nothing describes it. */
export function vehicleTitle(v: Described): string {
  const parts = [
    v.modelYear ? String(v.modelYear) : '',
    makeName(v.makeLabel || v.makeCode || ''),
    v.model || '',
  ].filter(Boolean);
  return parts.length > 0 ? parts.join(' ') : 'Vehicle';
}

/** "Blue", "Blue over white" (two-tone: front or top first, D3), or undefined. */
export function colourText(primary?: string | null, secondary?: string | null): string | undefined {
  if (!primary) return undefined;
  return secondary ? `${primary} over ${secondary}` : primary;
}

/** "ABC1234 (TX)", "ABC1234 (state unknown)". */
export function plateText(number?: string | null, state?: string | null): string {
  if (!number) return '—';
  return `${number} (${state || 'state unknown'})`;
}

/** VehicleTypes.Label: the fixed types' own words, where no picklist item labels them. */
const typeLabels: Record<string, string> = {
  RecreationalVehicle: 'Recreational Vehicle',
  ConstructionEquipment: 'Construction Equipment',
  FarmEquipment: 'Farm Equipment',
};

/** The fixed vehicle types (VehicleTypes): a shared record cannot hold one agency's local addition (D3). */
export const vehicleTypes = [
  'Automobile',
  'Truck',
  'Motorcycle',
  'Trailer',
  'RecreationalVehicle',
  'Bus',
  'ConstructionEquipment',
  'FarmEquipment',
  'Aircraft',
  'Boat',
  'Other',
] as const;

export const vehicleTypeLabel = (value: string, picklistLabel?: string | null) =>
  picklistLabel || typeLabels[value] || value;

/** The fixed person roles (VehiclePersonRoles, D5), with their words when the agency's picklist has none. */
export const personRoles = [
  { id: 'RegisteredOwner', label: 'Registered owner' },
  { id: 'Lienholder', label: 'Lienholder' },
  { id: 'Lessee', label: 'Lessee' },
  { id: 'KnownUser', label: 'Known user' },
] as const;

/** What a person link rests on (VehiclePersonBases, D5): Registration marks motor vehicle records (1.19, DPPA). */
export const personBases = [
  { id: 'Registration', label: 'State registration or title record' },
  { id: 'Report', label: 'A report' },
  { id: 'OwnerStatement', label: "The owner's statement" },
  { id: 'Other', label: 'Other' },
] as const;

/** "Doe, John Q" for a person; the business name for a business; "Name withheld" with no name to show. */
export function personName(p: {
  lastOrBusinessName?: string | null;
  firstName?: string | null;
  middleName?: string | null;
}): string {
  if (!p.lastOrBusinessName) return 'Name not readable';
  const given = [p.firstName, p.middleName].filter(Boolean).join(' ');
  return given ? `${p.lastOrBusinessName}, ${given}` : p.lastOrBusinessName;
}

/** The calendar date of a date the API writes as midnight ("2026-11-20T00:00:00"). */
export function calendarDate(value: string | null | undefined): string {
  return value ? value.slice(0, 10) : '';
}

/** Current first, then ended (latest first), then removed. */
export function byHistory<T extends { isRemoved: boolean; isCurrent: boolean; fromDate?: string | null }>(
  items: readonly T[],
) {
  const rank = (i: T) => (i.isRemoved ? 2 : i.isCurrent ? 0 : 1);
  return [...items].sort((a, b) => rank(a) - rank(b) || (b.fromDate ?? '').localeCompare(a.fromDate ?? ''));
}

/** Today in a time zone, as YYYY-MM-DD: the agency's date, which the server checks dates against. */
export function todayIn(timeZone: string, now: number = Date.now()): string {
  // en-CA formats as YYYY-MM-DD.
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

/** "From 2024-03-01", "2024-03-01 to 2025-06-30", "Until 2025-06-30", or undefined with no dates. */
export function dateRange(from?: string | null, to?: string | null): string | undefined {
  const f = calendarDate(from);
  const t = calendarDate(to);
  if (f && t) return `${f} to ${t}`;
  if (f) return `From ${f}`;
  if (t) return `Until ${t}`;
  return undefined;
}

/** An entry's owner record on a report, as the vehicle's reports list says it: "Incident 26-004583", "Arrest 1042". */
export function reportLabel(r: { ownerType: string; ownerNumber?: string | null; ownerRecordNumber?: number | null }) {
  const number = r.ownerNumber || (r.ownerRecordNumber != null ? String(r.ownerRecordNumber) : '');
  return number ? `${r.ownerType} ${number}` : r.ownerType;
}

const reportTypePlurals: Record<string, string> = { Incident: 'incidents', Arrest: 'arrests', Citation: 'citations' };
/** Each report type's module (`ModuleCatalog` key), which the agency may switch off. */
const reportTypeModules: Record<string, string> = { Incident: 'incidents', Arrest: 'arrests', Citation: 'citations' };

function typeList(types: readonly string[]): string {
  const names = types.map((t) => reportTypePlurals[t] ?? t.toLowerCase());
  const last = names.pop() ?? '';
  const list = names.length === 0 ? last : `${names.join(', ')} and ${last}`;
  return `${list.charAt(0).toUpperCase()}${list.slice(1)}`;
}

/**
 * The report types the server withheld from a vehicle's reports, said as their cause: the agency switched the module
 * off, or the user's roles do not read them (#515). Undefined when nothing is withheld.
 */
export function withheldReportsText(
  types: readonly string[],
  switchedOffModules: readonly string[] = [],
): string | undefined {
  const off = types.filter((t) => switchedOffModules.includes(reportTypeModules[t] ?? ''));
  const roles = types.filter((t) => !off.includes(t));
  const sentences = [
    roles.length > 0 ? `${typeList(roles)} are withheld: your roles cannot read them.` : '',
    off.length > 0 ? `${typeList(off)} are switched off for this agency.` : '',
  ].filter(Boolean);
  return sentences.length > 0 ? sentences.join(' ') : undefined;
}

/** "Stolen, Arlington PD; Towed, Fort Worth PD" (D7): only the status and the agency, never a date or a report. */
export function noticesText(notices: readonly { statusLabel: string; agencyName: string }[]): string | undefined {
  if (notices.length === 0) return undefined;
  return notices.map((n) => `${n.statusLabel}, ${n.agencyName}`).join('; ');
}
