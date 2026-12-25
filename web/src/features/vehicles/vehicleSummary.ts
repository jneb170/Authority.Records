// The words of a vehicle's header (roadmap 4.13, D1 and D2): the vehicle, then its owner, its plate and VIN, and its
// status. Pure functions over answers the server already gave this user for the parts below. What the user may not read,
// or what could not be read, is said to be so and never "none". Another agency's notice (stolen, towed) is the warning
// above the cells, in full; no cell says that a vehicle is not stolen, or has no status.
import type { SummaryCell } from '../../components/RecordSummary';
import type { Source } from '../../components/sourceState';
import { formatWallDate } from '../../time/wallClock';
import { VinStates, type Vehicle, type VehiclePersonLink, type VehicleStatusEntry } from './api';
import { byHistory, colourText, personName, plateText, vehicleTitle, vehicleTypeLabel } from './display';

export interface VehicleWords {
  /** The user's agency's status entries, as the Status part reads them. */
  status: Source<{ entries: VehicleStatusEntry[] }>;
  /** An instant on the agency's clock. */
  when: (utc: string) => string;
}

const andMore = (first: string, others: number) => (others > 0 ? `${first} + ${others} more` : first);

/**
 * The registered owners now, in the order of the Owners and people part: no link that ended or was removed, and nobody
 * counted twice when a merge left a link on the old record beside the survivor's own.
 */
function ownersOf(links: readonly VehiclePersonLink[]): VehiclePersonLink[] {
  const owners = byHistory(links).filter((l) => l.role === 'RegisteredOwner' && l.isCurrent && !l.isRemoved);
  const numbers = new Set(owners.map((l) => l.nameRecordNumber));
  return owners.filter((l) => l.mergedIntoNameRecordNumber == null || !numbers.has(l.mergedIntoNameRecordNumber));
}

function whoCell(links: Vehicle['personLinks']): SummaryCell {
  // Null is withheld, not empty: the server sends the people only to a user with name.read.
  if (!links) return { label: 'Who', lines: ['Your role cannot read names'], muted: true };
  const [owner, ...others] = ownersOf(links);
  // "Listed", not "no owner": the server leaves out a link this user may not see without saying so.
  if (!owner) return { label: 'Who', lines: ['No owner listed'], muted: true };
  return {
    label: 'Who',
    lines: [andMore(personName(owner), others.length)],
    muted: !owner.lastOrBusinessName,
    notes: [owner.roleLabel],
  };
}

function whatCell(vehicle: Vehicle): SummaryCell {
  const [plate, ...others] = byHistory(vehicle.plates).filter((p) => p.isCurrent && !p.isRemoved);
  const look = [
    colourText(
      vehicle.primaryColorLabel || vehicle.primaryColorCode,
      vehicle.secondaryColorLabel || vehicle.secondaryColorCode,
    ),
    vehicle.vehicleTypeCode ? vehicleTypeLabel(vehicle.vehicleTypeCode, vehicle.vehicleTypeLabel) : undefined,
  ].filter(Boolean);
  return {
    label: 'What',
    lines: [
      plate ? andMore(plateText(plate.number, plate.stateLabel || plate.stateCode), others.length) : 'No plate listed',
    ],
    muted: !plate,
    notes: [
      ...(look.length > 0 ? [look.join(', ')] : []),
      vehicle.vinState === VinStates.known && vehicle.vin ? `VIN ${vehicle.vin}` : 'VIN unknown',
    ],
  };
}

/** When the vehicle was entered, which only the agency that entered it is told (1.9 D20). */
function enteredCell(vehicle: Vehicle, when: VehicleWords['when'], notes: string[] = []): SummaryCell {
  if (!vehicle.enteredByYourAgency)
    return { label: 'When', lines: ['Entered by another agency in your jurisdiction'], muted: true, notes };
  if (!vehicle.createdAtUtc) return { label: 'When', lines: ['Entered by your agency'], muted: true, notes };
  return { label: 'When', lines: [when(vehicle.createdAtUtc)], notes: ['Entered in the index', ...notes] };
}

function whenCell(vehicle: Vehicle, { status, when }: VehicleWords): SummaryCell {
  if (status.status === 'loading') return { label: 'When', loading: true };
  if (status.status === 'failed') return enteredCell(vehicle, when, ['Your agency’s status could not be read']);
  // The server's order: the newest date first.
  const latest = status.status === 'read' ? status.data.entries.find((e) => !e.isRemoved) : undefined;
  if (!latest) return enteredCell(vehicle, when);
  return {
    label: 'When',
    lines: [
      `${latest.statusLabel || latest.status || 'Status not in your list'}, ${formatWallDate(latest.effectiveDate)}`,
    ],
    // "Listed", and for everybody alike: a newer status whose report is sealed is left out without a word.
    notes: ['Newest status listed for your agency'],
  };
}

export function vehicleSummary(vehicle: Vehicle, words: VehicleWords) {
  return {
    headline: vehicleTitle(vehicle),
    cells: [whoCell(vehicle.personLinks), whatCell(vehicle), whenCell(vehicle, words)],
  };
}
