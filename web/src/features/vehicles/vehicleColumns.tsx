// The columns of the vehicle list and of the plate and VIN search, so both tables say a vehicle the same way. The rows
// carry no lock holder, so a lock shows as "Locked" (the vehicle's page names whose it is).
import type { DataColumn } from '../../components/DataTable';
import { LockBadge } from '../../components/LockBadge';
import { VehicleSort, VinStates, type VehicleListItem } from './api';
import { colourText, plateText, vehicleTitle } from './display';
import styles from './vehicles.module.css';

/** The VIN as listed: the VIN, "Unknown", and a word when it was accepted with warnings (D2). */
function vinCell(v: VehicleListItem) {
  if (v.vinState !== VinStates.known || !v.vin) return <span className={styles.muted}>Unknown</span>;
  return (
    <>
      <span className={styles.mono}>{v.vin}</span>
      {v.hasVinWarnings && <span className={styles.muted}> · accepted with warnings</span>}
    </>
  );
}

const title: DataColumn<VehicleListItem> = {
  id: 'vehicle',
  header: 'Vehicle',
  width: 12,
  isRowHeader: true,
  phone: 'title',
  // A vehicle with no VIN, plate or owner-applied number is the entering agency's only (D1): said, since it is not in
  // the shared index.
  cell: (v) => (
    <span className={styles.name}>
      {vehicleTitle(v)}
      {!v.isIdentified && <span className={styles.muted}> · your agency only</span>}
    </span>
  ),
};

const recordNumber: DataColumn<VehicleListItem> = {
  id: 'recordNumber',
  header: 'Record #',
  width: 5.5,
  cell: (v) => <span className={styles.mono}>{v.recordNumber}</span>,
};

const plate: DataColumn<VehicleListItem> = {
  id: 'plate',
  header: 'Current plate',
  width: 8,
  phoneLabel: 'Plate',
  cell: (v) =>
    v.currentPlateNumber ? (
      <span className={styles.mono}>{plateText(v.currentPlateNumber, v.currentPlateStateCode)}</span>
    ) : (
      <span className={styles.muted}>None</span>
    ),
};

const vin: DataColumn<VehicleListItem> = { id: 'vin', header: 'VIN', width: 10.5, cell: vinCell };

const color: DataColumn<VehicleListItem> = {
  id: 'color',
  header: 'Color',
  width: 6,
  cell: (v) => colourText(v.primaryColorLabel || v.primaryColorCode, v.secondaryColorCode) ?? '—',
};

const lock: DataColumn<VehicleListItem> = {
  id: 'lock',
  header: 'Lock',
  width: 5.5,
  cell: (v) => (v.isLocked ? <LockBadge isYou={false} /> : <span className={styles.muted}>Not locked</span>),
};

const year: DataColumn<VehicleListItem> = {
  id: 'year',
  header: 'Year',
  width: 4,
  sortKey: VehicleSort.modelYear,
  cell: (v) => (v.modelYear ? String(v.modelYear) : '—'),
};

export const listColumns: DataColumn<VehicleListItem>[] = [
  title,
  { ...recordNumber, sortKey: VehicleSort.recordNumber },
  year,
  plate,
  vin,
  color,
  lock,
];

export const searchColumns: DataColumn<VehicleListItem>[] = [title, recordNumber, plate, vin, color];
