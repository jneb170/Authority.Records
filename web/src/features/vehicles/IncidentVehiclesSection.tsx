// The vehicles on an incident (roadmap 1.9, D12; GET/POST /api/v1/incidents/{id}/vehicles): each vehicle the report
// lists, numbered on the report ("Vehicle 2", D13) and the same number in every role, with its role (suspect vehicle,
// towed, crash...), the date, the report's copy of the vehicle and of the plate seen, and what this report says about
// it: the driver and owner as recorded, damage, the commercial and hazardous-material flags, remarks. Putting a
// vehicle on the report, saving its facts, changing its role or date, refreshing the copy and taking it off need no
// lock on the incident; the report's status rules are the server's, mirrored in reportRules.ts.
//
// A stolen or recovered vehicle is recorded once (D24): as property on the report, a property item naming the vehicle,
// whose NIBRS facts (loss type, value, recovery date) the property section holds. Those entries are listed here
// read-only, with property.read only (withheld, never shown as none, without it), and "Add a stolen or recovered
// vehicle" makes them through the property requests. The incident screen renders this panel only for a user who holds
// vehicle.read: without it, the panel is withheld, never shown empty.
import { useEffect, useEffectEvent, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Link } from '@tanstack/react-router';
import { CalendarDays, Pencil, Plus, RefreshCw, Trash2 } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { picklistQuery } from '../../api/lookups';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { focusIfDialogLostIt } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import {
  PersonInRowNote,
  textWithheldHint,
  vehicleRoleHeldHint,
  vehicleWithheldHint,
} from '../../components/PseudonymNote';
import { StatusMessage } from '../../components/StatusMessage';
import type { RecentRecord } from '../recent/api';
import { recentTitle } from '../recent/recentList';
import { useNoteUsed, useRecordField } from '../recent/recordFields';
import { formatInstant, toLocalInput, utcInstant } from '../../time/zonedTime';
import {
  VehicleLossTypes,
  VehiclePicklists,
  VinStates,
  changeVehicleRole,
  createVehicleProperty,
  incidentVehiclesQuery,
  linkVehicle,
  linkVehicleProperty,
  motorVehicleDescriptions,
  refreshVehicleCopy,
  saveVehicleFacts,
  unlinkVehicle,
  vehicleKeys,
  vehicleQuery,
  type PicklistItem,
  type ReportPropertyVehicle,
  type ReportVehicle,
  type ReportVehicleFacts,
} from './api';
import { calendarDate, colourText, personName, plateText, todayIn, vehicleTitle } from './display';
import { NameLink, NamePicker, nameByIdQuery, type ChosenName } from './NamePicker';
import { vehicleReportRules, type ApprovalState, type VehicleReportRules } from './reportRules';
import { VehiclePicker, type ChosenVehicle } from './VehiclePicker';
import { acceptedWarningsText } from './vin';
import styles from './vehicles.module.css';
import { Dd, StandIn, isStandIn } from '../../components/Value';
import { OpeningRow, RowFact, openingRowList, useOpenedRow } from '../../components/OpeningRow';

type Incident = components['schemas']['IncidentDto'];

/** VehicleInvolvement's limits. */
const factLimits = { damage: 500, remarks: 2000 } as const;

export interface IncidentVehiclesSectionProps {
  incident: Incident;
  settings: AgencySettings;
  /** The section's heading id, for the incident page's card (aria-labelledby). */
  headingId: string;
  /** On an approved report: whether the user's amendment is open, and whether they may open one. */
  approval?: ApprovalState | undefined;
  /** Opens with its Add form showing: the part was folded, and its button on the card pressed (components/EmptyParts). */
  startAdding?: boolean | undefined;
  /**
   * The reading layout (roadmap 4.13, D4): each vehicle is a short row that opens to what the card holds. Left out, the
   * cards of the report being edited.
   */
  rows?: boolean | undefined;
  /** Opens with this vehicle in its Add form: dropped on the folded part from the Recent panel, or put there with "Use". */
  startWith?: RecentRecord | undefined;
}

export function IncidentVehiclesSection({
  incident,
  settings,
  headingId,
  approval,
  startAdding = false,
  rows = false,
  startWith,
}: IncidentVehiclesSectionProps) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data, error } = useQuery(incidentVehiclesQuery(incident.id));
  const rules = vehicleReportRules(incident, user, approval);
  const [adding, setAdding] = useState<'vehicle' | 'property' | undefined>(
    !startAdding || startWith ? undefined : rules.canLink ? 'vehicle' : rules.canAddAsProperty ? 'property' : undefined,
  );
  // The vehicle the Add form opens with, from the Recent panel (roadmap 5.1).
  const [given, setGiven] = useState<FoundVehicle>();
  const recent = useRecordField({
    kind: 'vehicle',
    label: 'Vehicles',
    hint: 'Drop here to add this vehicle to the report.',
    // Never by what is on the report: the server says so when the vehicle is added, as after a search.
    enabled: rules.canLink && !rows,
    value: undefined,
    // The form is a window with its own ways back, "Choose another vehicle" and Cancel, so nothing more is offered here.
    take: (record) => {
      setDone(undefined);
      setGiven({ id: record.recordId, recordNumber: record.recordNumber, title: recentTitle(record) });
      setAdding('vehicle');
      return undefined;
    },
  });
  const startWithVehicle = useEffectEvent(() => startWith && recent.put(startWith));
  useEffect(() => startWithVehicle(), []);
  const [done, setDone] = useState<{ kind: 'success' | 'info'; text: string }>();
  const zone = incident.occurredOnTimeZoneId ?? settings.timeZoneId;
  const incidentDate = incident.occurredOn
    ? toLocalInput(utcInstant(incident.occurredOn), zone).slice(0, 10)
    : undefined;
  const today = todayIn(settings.timeZoneId);
  const dates = { today, incidentDate };

  // The button that opened the dialog is gone when it stood on the card of what is not on the report.
  const close = () => {
    setAdding(undefined);
    setGiven(undefined);
    focusIfDialogLostIt(() => document.getElementById(headingId));
  };

  const refresh = async () => {
    // The incident's vehicles and property, and the vehicles' own report lists, which name this incident.
    await queryClient.invalidateQueries({ queryKey: ['incidents', 'detail', incident.id] });
    await queryClient.invalidateQueries({ queryKey: ['vehicles', 'detail'] });
  };

  const vehicles = data?.vehicles ?? [];
  return (
    <div {...recent.fieldProps} className={`${styles.stack} ${recent.fieldProps.className}`}>
      {error ? <ProblemMessage error={error} action="Could not load the vehicles on this report" /> : null}
      {rules.reason && <p className={styles.muted}>{rules.reason}</p>}
      {done && (
        <StatusMessage kind={done.kind} dismissible onDismiss={() => setDone(undefined)}>
          {done.text}
        </StatusMessage>
      )}
      {!error && !data && (
        <p aria-busy="true" className={styles.muted}>
          Loading the vehicles…
        </p>
      )}
      {data && vehicles.length === 0 && <p className={styles.muted}>No vehicle is listed on this report.</p>}
      {vehicles.length > 0 && (
        <ul className={rows ? openingRowList : styles.entries} aria-labelledby={headingId}>
          {vehicles.map((entry) => (
            <EntryCard
              key={entry.involvementId}
              entry={entry}
              rows={rows}
              incidentId={incident.id}
              rules={rules}
              dates={dates}
              zone={zone}
              clock={settings.timeDisplayFormat}
              onChanged={async (text) => {
                await refresh();
                setDone({ kind: 'success', text });
              }}
            />
          ))}
        </ul>
      )}
      {data && <PropertyVehicles entries={data.propertyVehicles} />}
      {(rules.canLink || rules.canAddAsProperty) && (
        <div className={styles.formActions}>
          {rules.canLink && (
            <Button onPress={() => setAdding('vehicle')}>
              <Plus aria-hidden="true" />
              Add a vehicle
            </Button>
          )}
          {rules.canAddAsProperty && (
            <Button onPress={() => setAdding('property')}>
              <Plus aria-hidden="true" />
              Add a stolen or recovered vehicle
            </Button>
          )}
        </div>
      )}
      {adding === 'vehicle' && (
        <LinkDialog
          incidentId={incident.id}
          dates={dates}
          startWith={given}
          onCancel={close}
          onLinked={async (linkedToExisting, title) => {
            close();
            await refresh();
            setDone(
              linkedToExisting
                ? {
                    kind: 'info',
                    text: `${title} is already on this report in that role. Nothing was changed: the facts you entered were not applied. Edit the entry to change them.`,
                  }
                : { kind: 'success', text: `${title} put on the report.` },
            );
          }}
        />
      )}
      {adding === 'property' && (
        <PropertyVehicleDialog
          incidentId={incident.id}
          recoveredOnly={rules.propertyRecoveredOnly}
          dates={dates}
          onReport={data?.propertyVehicles ?? []}
          onCancel={close}
          onDone={async (text, kind) => {
            close();
            await refresh();
            await queryClient.invalidateQueries({ queryKey: ['property'] });
            setDone({ kind, text });
          }}
        />
      )}
      {recent.note}
    </div>
  );
}

/** What the Add form needs of the vehicle it puts on the report. */
type FoundVehicle = Pick<ChosenVehicle, 'id' | 'recordNumber' | 'title'>;

interface Dates {
  today: string;
  incidentDate: string | undefined;
}

/** What is wrong with a date on the report (InvolvementRules.EnsureReportDateAsync), or undefined. */
function dateIssue(date: string, dates: Dates, required: boolean): string | undefined {
  if (date === '') return required ? 'Enter the date.' : undefined;
  if (date > dates.today) return 'The date cannot be after today.';
  if (dates.incidentDate && date < dates.incidentDate) return 'The date cannot be before the incident.';
  return undefined;
}

/** The roles a vehicle may take on a report: the agency's list, without Stolen and Recovered, which are property (D24). */
function useVehicleRoles() {
  const { data, error } = useQuery(picklistQuery(VehiclePicklists.involvementRole));
  const usable = (data ?? []).filter((r) => !['stolen', 'recovered'].includes(r.value.trim().toLowerCase()));
  return { roles: usable, error };
}

/** One entry: the report's copy of the vehicle, its role and date, the report's facts, and what may be done with it. */
function EntryCard({
  entry,
  rows,
  incidentId,
  rules,
  dates,
  zone,
  clock,
  onChanged,
}: {
  entry: ReportVehicle;
  /** A short row that opens (the reading layout), not a card. */
  rows: boolean;
  incidentId: string;
  rules: VehicleReportRules;
  dates: Dates;
  zone: string;
  clock: string;
  onChanged: (text: string) => Promise<void>;
}) {
  const [editing, setEditing] = useState<'facts' | 'role'>();
  const [confirm, setConfirm] = useState<'refresh' | 'unlink'>();
  const [error, setError] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const title = `Vehicle ${entry.vehicleNumber}: ${vehicleTitle(entry)}`;
  // The vehicle's record number is 0 when the reader cannot see the vehicle (the server's guards keep that from
  // happening to a vehicle on the reader's own report, so this is a safeguard): its facts and copy need the vehicle
  // (VehicleReportRules.FindVehicleAsync), so they are not offered.
  const visible = entry.vehicleRecordNumber !== 0;
  // A vehicle that leads back to a victim whose name the user may not see (1.27) comes without its record: its facts can
  // still be saved, which keeps the plate the user was not shown, and its copy refreshed.
  const withheld = entry.vehicleWithheld ?? false;
  const roleHeld = isRoleHeld(entry);
  const date = calendarDate(entry.involvedOn);

  const act = async (what: 'refresh' | 'unlink') => {
    setConfirm(undefined);
    setError(undefined);
    setBusy(true);
    try {
      if (what === 'refresh') {
        await refreshVehicleCopy(incidentId, entry.involvementId);
        await onChanged(`The report's copy of vehicle ${entry.vehicleNumber} now shows the vehicle as it is.`);
      } else {
        await unlinkVehicle(incidentId, entry.involvementId);
        await onChanged(`Vehicle ${entry.vehicleNumber} taken off the report as ${entry.roleLabel}.`);
      }
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  };

  const headingId = `vehicle-entry-${entry.involvementId}`;
  // A question, a dialog and a refusal are never behind a closed row.
  const kept = editing !== undefined || confirm !== undefined || busy || error !== undefined;
  const [opened, setOpened] = useOpenedRow(headingId, rows && kept);
  const vinWarnings = acceptedWarningsText(entry.vinWarnings ?? []);
  const plate = withheld
    ? 'Withheld'
    : entry.plateNumber
      ? plateText(entry.plateNumber, entry.plateStateCode)
      : 'None seen';
  return (
    <OpeningRow
      headingId={headingId}
      heading={
        entry.vehicleId && visible ? (
          <Link to="/vehicles/$vehicleId" params={{ vehicleId: entry.vehicleId }}>
            {title}
          </Link>
        ) : (
          title
        )
      }
      about={`${title} (${entry.roleLabel})`}
      opens={rows}
      open={opened}
      onOpenChange={setOpened}
      held={kept}
      cardClassName={styles.entry}
      headClassName={styles.entryHead}
      titleClassName={styles.entryTitle}
      marks={
        <>
          <span className={styles.badge}>{entry.roleLabel}</span>
          {date && <span className={styles.muted}>{date}</span>}
        </>
      }
      // The plate seen and the color, in the words the opened row uses; that no plate was seen is left to the opened row.
      facts={
        <>
          {(withheld || entry.plateNumber) && (
            <RowFact mono standIn={isStandIn(plate)}>
              {plate}
            </RowFact>
          )}
          {entry.primaryColorCode && (
            <RowFact>
              {colourText(
                entry.primaryColorLabel || entry.primaryColorCode,
                entry.secondaryColorLabel || entry.secondaryColorCode,
              )}
            </RowFact>
          )}
        </>
      }
      // What never folds (D3): why the vehicle is withheld, a driver's or owner's withheld name or the pseudonym to use on
      // what leaves, and the warnings. The opened row says each among its facts.
      always={
        rows && !opened && !kept ? (
          <>
            {withheld && <p className={styles.muted}>{vehicleWithheldHint}</p>}
            <PersonInRowNote as="Driver" pseudonym={entry.driverPseudonym} withheld={entry.driverWithheld} />
            <PersonInRowNote as="Owner" pseudonym={entry.ownerPseudonym} withheld={entry.ownerWithheld} />
            {entry.carriesHazardousMaterial && <p>Hazardous material</p>}
            {vinWarnings && <p className={styles.muted}>VIN check: {vinWarnings}</p>}
          </>
        ) : undefined
      }
    >
      {error !== undefined && (
        <ProblemMessage error={error} action="Could not change the vehicle" onDismiss={() => setError(undefined)} />
      )}
      <CopyFacts entry={entry} zone={zone} clock={clock} />
      {(rules.canEditFacts || rules.canLink || rules.canRefresh || rules.canUnlink) && (
        <div className={styles.formActions}>
          {rules.canEditFacts && (visible || withheld) && (
            <Button isDisabled={busy} onPress={() => setEditing('facts')}>
              <Pencil aria-hidden="true" />
              Edit the facts of vehicle {entry.vehicleNumber} as {entry.roleLabel}
            </Button>
          )}
          {rules.canLink && (
            <Button variant="quiet" isDisabled={busy} onPress={() => setEditing('role')}>
              <CalendarDays aria-hidden="true" />
              Change role or date
            </Button>
          )}
          {rules.canRefresh && (visible || withheld) && (
            <Button variant="quiet" isDisabled={busy} onPress={() => setConfirm('refresh')}>
              <RefreshCw aria-hidden="true" />
              Refresh the report&apos;s copy
            </Button>
          )}
          {rules.canUnlink && !roleHeld && (
            <Button variant="quiet" isDisabled={busy} onPress={() => setConfirm('unlink')}>
              <Trash2 aria-hidden="true" />
              Take off the report
            </Button>
          )}
        </div>
      )}
      {editing === 'facts' && (
        <FactsDialog
          entry={entry}
          incidentId={incidentId}
          // A closed report keeps the copy of the plate seen it was closed with (the server refuses a change of it).
          canChangePlate={rules.canRefresh}
          onCancel={() => setEditing(undefined)}
          onSaved={async () => {
            setEditing(undefined);
            await onChanged(`The facts of vehicle ${entry.vehicleNumber} saved.`);
          }}
        />
      )}
      {editing === 'role' && (
        <RoleDialog
          entry={entry}
          incidentId={incidentId}
          dates={dates}
          onCancel={() => setEditing(undefined)}
          onSaved={async () => {
            setEditing(undefined);
            await onChanged(`Vehicle ${entry.vehicleNumber}'s role or date changed.`);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={confirm === 'refresh'}
        title={`Refresh the report's copy of vehicle ${entry.vehicleNumber}?`}
        confirmLabel="Refresh"
        onCancel={() => setConfirm(undefined)}
        onConfirm={() => void act('refresh')}
      >
        The report&apos;s copy of the vehicle and of the plate seen is replaced by the vehicle as it is now, in every
        role it has on this report.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirm === 'unlink'}
        title={`Take vehicle ${entry.vehicleNumber} off the report as ${entry.roleLabel}?`}
        confirmLabel="Take off"
        onCancel={() => setConfirm(undefined)}
        onConfirm={() => void act('unlink')}
      >
        The entry is kept as history. The vehicle stays in the index, and its number on this report is never reused.
      </ConfirmDialog>
    </OpeningRow>
  );
}

function Fact({
  label,
  children,
  mono,
  wide,
}: {
  label: string;
  children: React.ReactNode;
  mono?: boolean;
  wide?: boolean;
}) {
  return (
    <div className={[styles.fact, wide ? styles.factWide : ''].join(' ')}>
      <dt>{label}</dt>
      <Dd className={mono ? styles.mono : undefined}>{children}</Dd>
    </div>
  );
}

/** The person a report recorded as driver or owner, or their pseudonym where the user may not see them (1.27). */
function RecordedPerson({
  id,
  pseudonym,
  withheld,
  canRead,
}: {
  id: string | null | undefined;
  pseudonym: string | null | undefined;
  withheld: boolean;
  canRead: boolean;
}) {
  if (withheld) return <StandIn>{`${pseudonym ?? 'Name withheld'} (pseudonym)`}</StandIn>;
  if (!id) return null;
  return (
    <>
      {canRead ? <NameLink id={id} /> : <StandIn>A person is recorded; your role cannot read names.</StandIn>}
      {pseudonym && ` (pseudonym on file: use ${pseudonym} on anything that leaves)`}
    </>
  );
}

/** The report's copy of the vehicle and the plate seen, and the report's facts, as text. */
function CopyFacts({ entry, zone, clock }: { entry: ReportVehicle; zone: string; clock: string }) {
  const user = useCurrentUser();
  const canReadNames = hasPermission(user, Permissions.nameRead);
  const warnings = acceptedWarningsText(entry.vinWarnings ?? []);
  const flags = [
    entry.isCommercial ? 'Commercial vehicle' : '',
    entry.carriesHazardousMaterial ? 'Hazardous material' : '',
  ]
    .filter(Boolean)
    .join(', ');
  return (
    <dl className={styles.facts}>
      <Fact label="Plate seen" mono>
        {entry.vehicleWithheld
          ? 'Withheld'
          : entry.plateNumber
            ? plateText(entry.plateNumber, entry.plateStateCode)
            : 'None seen'}
      </Fact>
      <Fact label="VIN" mono>
        {entry.vehicleWithheld ? 'Withheld' : entry.vinState === VinStates.known && entry.vin ? entry.vin : 'Unknown'}
      </Fact>
      {entry.vehicleWithheld && (
        <Fact label="Why withheld" wide>
          <StandIn>{vehicleWithheldHint}</StandIn>
        </Fact>
      )}
      {warnings && (
        <Fact label="VIN check" wide>
          {warnings}
        </Fact>
      )}
      {entry.styleLabel || entry.styleCode ? <Fact label="Style">{entry.styleLabel || entry.styleCode}</Fact> : null}
      {entry.primaryColorCode && (
        <Fact label="Color">
          {colourText(
            entry.primaryColorLabel || entry.primaryColorCode,
            entry.secondaryColorLabel || entry.secondaryColorCode,
          )}
        </Fact>
      )}
      {entry.vehicleTypeCode && <Fact label="Type">{entry.vehicleTypeLabel || entry.vehicleTypeCode}</Fact>}
      {entry.ownerAppliedNumberAsMarked && (
        <Fact label="Owner-applied number" mono>
          {entry.ownerAppliedNumberAsMarked}
        </Fact>
      )}
      {(entry.driverNameId || entry.driverWithheld) && (
        <Fact label="Driver">
          <RecordedPerson
            id={entry.driverNameId}
            pseudonym={entry.driverPseudonym}
            withheld={entry.driverWithheld ?? false}
            canRead={canReadNames}
          />
        </Fact>
      )}
      {(entry.ownerNameId || entry.ownerWithheld) && (
        <Fact label="Owner">
          <RecordedPerson
            id={entry.ownerNameId}
            pseudonym={entry.ownerPseudonym}
            withheld={entry.ownerWithheld ?? false}
            canRead={canReadNames}
          />
        </Fact>
      )}
      {flags && <Fact label="Flags">{flags}</Fact>}
      {entry.damage && (
        <Fact label="Damage" wide>
          <span className={styles.prewrap}>{entry.damage}</span>
        </Fact>
      )}
      {entry.features && (
        <Fact label="Features" wide>
          <span className={styles.prewrap}>{entry.features}</span>
        </Fact>
      )}
      {entry.remarks && (
        <Fact label="Remarks" wide>
          <span className={styles.prewrap}>{entry.remarks}</span>
        </Fact>
      )}
      {entry.copiedAtUtc && (
        <Fact label="Report’s copy taken">{formatInstant(utcInstant(entry.copiedAtUtc), zone, clock)}</Fact>
      )}
    </dl>
  );
}

/**
 * The property on the report that names a vehicle (D24): read-only here; its facts are the Property section's. Null
 * from the server without property.read: then said withheld, never shown as none.
 */
function PropertyVehicles({ entries }: { entries: ReportPropertyVehicle[] | null | undefined }) {
  if (entries === null || entries === undefined)
    return <p className={styles.muted}>Stolen or recovered vehicles are withheld: your roles cannot read property.</p>;
  if (entries.length === 0) return null;
  return (
    <section aria-labelledby="incident-property-vehicles" className={styles.stack}>
      <h3 id="incident-property-vehicles" className={styles.entryTitle}>
        As property (stolen, recovered)
      </h3>
      <p className={styles.muted}>Their value, dates and other facts are in the Property section.</p>
      <ul className={styles.entryList}>
        {entries.map((p) => (
          <li key={p.involvementId} className={styles.entryRow}>
            {p.propertyItemId ? (
              <Link to="/property/$propertyId" params={{ propertyId: p.propertyItemId }}>
                Item {p.itemNumber}
              </Link>
            ) : (
              <span>Item {p.itemNumber}</span>
            )}
            <span className={styles.badge}>{p.roleLabel}</span>
            {p.involvedOn && <span className={styles.muted}>{calendarDate(p.involvedOn)}</span>}
            {p.vehicleId ? (
              <Link to="/vehicles/$vehicleId" params={{ vehicleId: p.vehicleId }}>
                The vehicle
              </Link>
            ) : (
              <span className={styles.muted}>Its record is withheld from you.</span>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}

// The forms.

interface FactsValues {
  /** '' = the vehicle's current plate (the server's choice when it has exactly one); a plate's id; 'none' = no plate. */
  plate: string;
  driver: string | null;
  owner: string | null;
  damage: string;
  isCommercial: boolean;
  carriesHazardousMaterial: boolean;
  remarks: string;
}

const noPlate = 'none';

/**
 * The facts as a form opened on them, with what the screen withheld (roadmap 1.27 follow-up): the save sends the
 * incident version of a read whose entry is still this one.
 */
export function factsSnapshot(entry: ReportVehicle): string {
  return JSON.stringify([
    entry.plateId ?? null,
    entry.driverNameId ?? null,
    entry.ownerNameId ?? null,
    entry.damage ?? null,
    entry.isCommercial,
    entry.carriesHazardousMaterial,
    entry.remarks ?? null,
    entry.driverWithheld ?? false,
    entry.ownerWithheld ?? false,
    entry.textWithheld ?? false,
    entry.vehicleWithheld ?? false,
  ]);
}

/** What the entry came without, because it shows a victim's pseudonym in its place: the save keeps it. */
interface CameWithheld {
  vehicleWithheld: boolean;
  driverWithheld: boolean;
  ownerWithheld: boolean;
}

function toFacts(v: FactsValues, came?: CameWithheld): ReportVehicleFacts {
  return {
    plateId: v.plate && v.plate !== noPlate ? v.plate : null,
    noPlateSeen: v.plate === noPlate,
    plateWithheld: came?.vehicleWithheld ?? false,
    driverNameId: v.driver,
    driverWithheld: came?.driverWithheld ?? false,
    ownerNameId: v.owner,
    ownerWithheld: came?.ownerWithheld ?? false,
    damage: v.damage.trim() || null,
    isCommercial: v.isCommercial,
    carriesHazardousMaterial: v.carriesHazardousMaterial,
    remarks: v.remarks.trim() || null,
  } satisfies Required<ReportVehicleFacts>;
}

/** A recorded person as the picker shows them: their name once read. */
function PersonField({
  id,
  label,
  value,
  onChange,
  withheld,
}: {
  id: string;
  label: string;
  value: string | null;
  onChange: (id: string | null) => void;
  /** The pseudonym shown in place of a person the user may not see (1.27): kept as it is. */
  withheld?: { pseudonym: string | null | undefined } | undefined;
}) {
  const user = useCurrentUser();
  const canRead = hasPermission(user, Permissions.nameRead);
  const [chosen, setChosen] = useState<ChosenName>();
  const read = useQuery({
    ...nameByIdQuery(value ?? ''),
    enabled: canRead && Boolean(value) && chosen?.id !== value,
  });
  if (withheld)
    return (
      <div>
        <p className={styles.fakeLabel}>{label}</p>
        <p className={styles.muted}>
          {`${withheld.pseudonym ?? 'Name withheld'} (pseudonym). The ${label.toLowerCase()} is a victim with a pseudonym; only a user who may see their name can change it.`}
        </p>
      </div>
    );
  if (!canRead)
    return (
      <div>
        <p className={styles.fakeLabel}>{label}</p>
        <p className={styles.muted}>
          {value ? 'A person is recorded; ' : ''}Your role cannot search names, so this cannot be chosen here.
        </p>
      </div>
    );
  const current: ChosenName | undefined = !value
    ? undefined
    : chosen?.id === value
      ? chosen
      : {
          id: value,
          label: read.data ? personName(read.data) : 'Recorded person',
          recordNumber: read.data?.recordNumber,
        };
  return (
    <NamePicker
      id={id}
      label={label}
      value={current}
      onChange={(n) => {
        setChosen(n);
        onChange(n?.id ?? null);
      }}
      removeLabel={`Remove the ${label.toLowerCase()}`}
    />
  );
}

/** The report's facts as fields: shared by the link form and the facts form. */
function FactsFields({
  formId,
  vehicleId,
  values,
  onChange,
  linking,
  withheld,
  canChangePlate = true,
}: {
  formId: string;
  /** The vehicle whose plates may be the plate seen; none until one is chosen. */
  vehicleId: string | undefined;
  values: FactsValues;
  onChange: (change: Partial<FactsValues>) => void;
  /** On a link, "the current plate" is offered as the default (the server takes it when there is exactly one). */
  linking: boolean;
  withheld?:
    | { driver?: string | null | undefined; owner?: string | null | undefined; text: boolean; vehicle: boolean }
    | undefined;
  /** False on a closed report, which keeps the plate seen it was closed with: the plate is shown, not offered. */
  canChangePlate?: boolean;
}) {
  const { data: vehicle } = useQuery({ ...vehicleQuery(vehicleId ?? ''), enabled: Boolean(vehicleId) });
  const plates = (vehicle?.plates ?? []).filter((p) => !p.isRemoved || p.id === values.plate);
  const options = [
    ...(linking ? [{ id: '', label: 'Its current plate (when it has exactly one)' }] : []),
    ...plates.map((p) => ({
      id: p.id,
      label: `${plateText(p.number, p.stateLabel || p.stateCode)}${p.isCurrent ? '' : ' (past plate)'}`,
    })),
    ...(values.plate && values.plate !== noPlate && !plates.some((p) => p.id === values.plate)
      ? [{ id: values.plate, label: 'The plate the report names' }]
      : []),
    { id: noPlate, label: 'No plate seen' },
  ];
  return (
    <>
      {withheld?.vehicle ? (
        <TextField
          id={`${formId}-plate`}
          label="Plate seen"
          value="Withheld"
          isReadOnly
          description={vehicleWithheldHint}
        />
      ) : canChangePlate ? (
        <SelectField
          id={`${formId}-plate`}
          label="Plate seen"
          options={options}
          selectedKey={values.plate}
          onSelectionChange={(plate) => onChange({ plate })}
          description="A change of the plate seen replaces the report's copy of the plate."
        />
      ) : (
        <TextField
          id={`${formId}-plate`}
          label="Plate seen"
          value={options.find((o) => o.id === values.plate)?.label ?? 'The plate the report names'}
          isReadOnly
          description="This report is closed: it keeps the plate seen it was closed with."
        />
      )}
      <PersonField
        id={`${formId}-driver`}
        label="Driver"
        value={values.driver}
        onChange={(driver) => onChange({ driver })}
        withheld={withheld?.driver !== undefined ? { pseudonym: withheld.driver } : undefined}
      />
      <PersonField
        id={`${formId}-owner`}
        label="Owner"
        value={values.owner}
        onChange={(owner) => onChange({ owner })}
        withheld={withheld?.owner !== undefined ? { pseudonym: withheld.owner } : undefined}
      />
      <TextField
        label="Damage"
        multiline
        rows={2}
        maxLength={factLimits.damage}
        value={values.damage}
        onChange={(damage) => onChange({ damage })}
        isReadOnly={withheld?.text}
        description={withheld?.text ? textWithheldHint : undefined}
        help={withheld?.text ? undefined : 'What this report saw; what the vehicle is goes on the vehicle.'}
      />
      <CheckboxField
        label="Commercial vehicle"
        isSelected={values.isCommercial}
        onChange={(isCommercial) => onChange({ isCommercial })}
      />
      <CheckboxField
        label="Carrying hazardous material"
        isSelected={values.carriesHazardousMaterial}
        onChange={(carriesHazardousMaterial) => onChange({ carriesHazardousMaterial })}
      />
      <TextField
        label="Remarks"
        multiline
        rows={3}
        maxLength={factLimits.remarks}
        value={values.remarks}
        onChange={(remarks) => onChange({ remarks })}
        isReadOnly={withheld?.text}
        description={withheld?.text ? textWithheldHint : undefined}
      />
    </>
  );
}

function DialogActions({ sending, label, onCancel }: { sending: boolean; label: string; onCancel: () => void }) {
  return (
    <div className={styles.dialogActions}>
      <Button variant="quiet" onPress={onCancel}>
        Cancel
      </Button>
      <Button variant="primary" type="submit" isDisabled={sending}>
        {label}
      </Button>
    </div>
  );
}

function RoleSelect({
  roles,
  value,
  onChange,
  error,
}: {
  roles: PicklistItem[];
  value: string;
  onChange: (id: string) => void;
  error?: string | undefined;
}) {
  return (
    <SelectField
      label="Role on this report"
      isRequired
      placeholder="Choose…"
      options={roles.map((r) => ({ id: r.id, label: r.label }))}
      selectedKey={value}
      onSelectionChange={onChange}
      description="A stolen or recovered vehicle is property: use Add a stolen or recovered vehicle."
      error={error}
    />
  );
}

/** Put a vehicle on the report: the vehicle, its role and date, and the report's facts. */
function LinkDialog({
  incidentId,
  dates,
  startWith,
  onCancel,
  onLinked,
}: {
  incidentId: string;
  dates: Dates;
  /** The vehicle it opens with, as if it had been found here. */
  startWith?: FoundVehicle | undefined;
  onCancel: () => void;
  onLinked: (linkedToExisting: boolean, title: string) => Promise<void>;
}) {
  const { roles, error: rolesError } = useVehicleRoles();
  const [vehicle, setVehicle] = useState(startWith);
  const noteUsed = useNoteUsed();
  const choose = (found: FoundVehicle) => {
    noteUsed('Vehicle', found.id);
    setVehicle(found);
  };
  const [roleId, setRoleId] = useState('');
  const [date, setDate] = useState('');
  const [facts, setFacts] = useState<FactsValues>({
    plate: '',
    driver: null,
    owner: null,
    damage: '',
    isCommercial: false,
    carriesHazardousMaterial: false,
    remarks: '',
  });
  const [errors, setErrors] = useState<Partial<Record<'vehicle' | 'role' | 'date', string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found: typeof errors = {
      vehicle: vehicle ? undefined : 'Choose the vehicle from the index.',
      role: roleId ? undefined : 'Choose the role.',
      date: dateIssue(date, dates, false),
    };
    setErrors(found);
    if (!vehicle || Object.values(found).some(Boolean)) return;
    setProblem(undefined);
    setSending(true);
    try {
      const result = await linkVehicle(incidentId, {
        vehicleId: vehicle.id,
        roleId,
        involvedOn: date || null,
        facts: toFacts(facts),
      });
      await onLinked(result.linkedToExisting, `Vehicle No. ${vehicle.recordNumber}`);
    } catch (e) {
      setProblem(e);
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog isOpen title="Add a vehicle to the report" onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not put the vehicle on the report" />}
        {rolesError ? <ProblemMessage error={rolesError} action="Could not load the vehicle roles" /> : null}
        {vehicle ? (
          <p className={styles.chosen}>
            <span>
              Vehicle: <strong>{vehicle.title}</strong>
              <span className={styles.muted}> · No. {vehicle.recordNumber}</span>
            </span>
            <Button
              variant="quiet"
              onPress={() => {
                setVehicle(undefined);
                // The plate seen is one of that vehicle's plates: another vehicle starts from its own current plate.
                setFacts((f) => ({ ...f, plate: '' }));
              }}
            >
              Choose another vehicle
            </Button>
          </p>
        ) : (
          <VehiclePicker id="incident-vehicle-picker" onChoose={choose} error={errors.vehicle} />
        )}
        <RoleSelect roles={roles} value={roleId} onChange={setRoleId} error={errors.role} />
        <TextField label="Date" type="date" value={date} onChange={setDate} error={errors.date} />
        <FactsFields
          formId="incident-vehicle-link"
          vehicleId={vehicle?.id}
          values={facts}
          onChange={(change) => setFacts((f) => ({ ...f, ...change }))}
          linking
        />
        <DialogActions sending={sending} label="Add to report" onCancel={onCancel} />
      </form>
    </FormDialog>
  );
}

/** Save what the report says about the vehicle (every fact replaced). */
function FactsDialog({
  entry,
  incidentId,
  canChangePlate,
  onCancel,
  onSaved,
}: {
  entry: ReportVehicle;
  incidentId: string;
  canChangePlate: boolean;
  onCancel: () => void;
  onSaved: () => Promise<void>;
}) {
  const [facts, setFacts] = useState<FactsValues>({
    // Withheld, the plate is sent as nothing at all, and the server keeps the one recorded.
    plate: entry.plateId ?? (entry.plateNumber || entry.vehicleWithheld ? '' : noPlate),
    driver: entry.driverNameId ?? null,
    owner: entry.ownerNameId ?? null,
    damage: entry.damage ?? '',
    isCommercial: entry.isCommercial,
    carriesHazardousMaterial: entry.carriesHazardousMaterial,
    remarks: entry.remarks ?? '',
  });
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  // The facts the form opened on and the incident's version they were read with (roadmap 1.27 follow-up, as the
  // property card does): the save reads the entry again and sends that read's version while the entry is still the one
  // opened on, else this one, so a form opened while a victim's pseudonym was in force is refused (409 `concurrency`)
  // once it is withdrawn, rather than saving the screened facts over the recorded ones, and the report's own save
  // meanwhile does not refuse it.
  const queryClient = useQueryClient();
  // Whether the plate, the driver or the owner came withheld is the opened entry's too: `facts` holds none then, and a later read that
  // shows it would have the save take it off the report.
  const [opened] = useState(() => ({
    facts: factsSnapshot(entry),
    version: entry.incidentVersion ?? null,
    vehicleWithheld: entry.vehicleWithheld ?? false,
    driverWithheld: entry.driverWithheld ?? false,
    ownerWithheld: entry.ownerWithheld ?? false,
  }));
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    setProblem(undefined);
    setSending(true);
    try {
      const now = (await queryClient.fetchQuery({ ...incidentVehiclesQuery(incidentId), staleTime: 0 })).vehicles.find(
        (e) => e.involvementId === entry.involvementId,
      );
      // A plate the report names that the dialog could not offer (one the user cannot see now) goes back as it is.
      await saveVehicleFacts(
        incidentId,
        entry.involvementId,
        toFacts(facts, opened),
        now && factsSnapshot(now) === opened.facts ? (now.incidentVersion ?? null) : opened.version,
      );
      await onSaved();
    } catch (e) {
      // Refused as stale: the entries are read again, so Cancel and Edit open the facts with the newer version; this
      // form keeps what was typed, and its version.
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
        void queryClient.invalidateQueries({ queryKey: vehicleKeys.onIncident(incidentId) });
      setProblem(e);
    } finally {
      setSending(false);
    }
  };
  return (
    <FormDialog isOpen title={`The facts of vehicle ${entry.vehicleNumber} as ${entry.roleLabel}`} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not save the facts" />}
        <FactsFields
          formId={`incident-vehicle-facts-${entry.involvementId}`}
          vehicleId={entry.vehicleRecordNumber ? (entry.vehicleId ?? undefined) : undefined}
          values={facts}
          onChange={(change) => setFacts((f) => ({ ...f, ...change }))}
          linking={false}
          canChangePlate={canChangePlate}
          withheld={{
            driver: entry.driverWithheld ? (entry.driverPseudonym ?? null) : undefined,
            owner: entry.ownerWithheld ? (entry.ownerPseudonym ?? null) : undefined,
            text: entry.textWithheld ?? false,
            vehicle: opened.vehicleWithheld,
          }}
        />
        <DialogActions sending={sending} label="Save facts" onCancel={onCancel} />
      </form>
    </FormDialog>
  );
}

/**
 * A victim's vehicle shown without its record: the role says whose it is, so the server keeps it there for a user who may
 * not see the victim's name (ScreenPseudonyms.EnsureMayTakeRoleAwayAsync).
 */
const isRoleHeld = (entry: ReportVehicle) => (entry.vehicleWithheld ?? false) && entry.roleValue === 'VictimVehicle';

/** Change the entry's role or date. A role change moves the entry to a new one, with its facts and vehicle number. */
function RoleDialog({
  entry,
  incidentId,
  dates,
  onCancel,
  onSaved,
}: {
  entry: ReportVehicle;
  incidentId: string;
  dates: Dates;
  onCancel: () => void;
  onSaved: () => Promise<void>;
}) {
  const { roles } = useVehicleRoles();
  const [roleId, setRoleId] = useState(entry.roleId);
  const [date, setDate] = useState(calendarDate(entry.involvedOn));
  const [errors, setErrors] = useState<Partial<Record<'role' | 'date', string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  // The entry's own role stays an option while it is not in the list (switched off since).
  const options: PicklistItem[] = roles.some((r) => r.id === entry.roleId)
    ? roles
    : [
        {
          id: entry.roleId,
          value: entry.roleValue,
          label: `${entry.roleLabel} (not in your agency's list)`,
        } as PicklistItem,
        ...roles,
      ];
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found = { role: roleId ? undefined : 'Choose the role.', date: dateIssue(date, dates, false) };
    setErrors(found);
    if (found.role || found.date) return;
    setProblem(undefined);
    setSending(true);
    try {
      await changeVehicleRole(incidentId, entry.involvementId, roleId, date || null);
      await onSaved();
    } catch (e) {
      setProblem(e);
    } finally {
      setSending(false);
    }
  };
  return (
    <FormDialog isOpen title={`Change the role or date of vehicle ${entry.vehicleNumber}`} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not change the role or date" />}
        {isRoleHeld(entry) ? (
          <TextField label="Role on this report" value={entry.roleLabel} isReadOnly description={vehicleRoleHeldHint} />
        ) : (
          <RoleSelect roles={options} value={roleId} onChange={setRoleId} error={errors.role} />
        )}
        <TextField label="Date" type="date" value={date} onChange={setDate} error={errors.date} />
        <DialogActions sending={sending} label="Save" onCancel={onCancel} />
      </form>
    </FormDialog>
  );
}

/**
 * A stolen or recovered vehicle (D24): the property item naming the vehicle, kept to the agency (api.ts says why), put on
 * the report in a stolen or recovered role with its value. An item this report already lists for the vehicle is used again (a recovery of the vehicle
 * stolen on this report), by the server where the vehicle is withheld from the user (1.27); otherwise one is made. The two steps are the property requests; if the second is refused,
 * the item made stays in the index, and the message says so.
 */
function PropertyVehicleDialog({
  incidentId,
  recoveredOnly,
  dates,
  onReport,
  onCancel,
  onDone,
}: {
  incidentId: string;
  /** On an archived report: a recovery only. */
  recoveredOnly: boolean;
  dates: Dates;
  onReport: ReportPropertyVehicle[];
  onCancel: () => void;
  onDone: (text: string, kind: 'success' | 'info') => Promise<void>;
}) {
  const descriptions = useQuery(picklistQuery(VehiclePicklists.propertyDescription));
  const roles = useQuery(picklistQuery(VehiclePicklists.propertyRole));
  const vehicleDescriptions = (descriptions.data ?? []).filter((d) =>
    (motorVehicleDescriptions as readonly string[]).includes(d.value),
  );
  const lossRoles = (roles.data ?? []).filter(
    (r) => r.value === VehicleLossTypes.recovered || (!recoveredOnly && r.value === VehicleLossTypes.stolen),
  );
  const [vehicle, setVehicle] = useState<ChosenVehicle>();
  const [code, setCode] = useState('');
  const [roleId, setRoleId] = useState('');
  const [date, setDate] = useState('');
  const [value, setValue] = useState('');
  const [valueUnknown, setValueUnknown] = useState(false);
  const [errors, setErrors] = useState<Partial<Record<'vehicle' | 'code' | 'role' | 'date' | 'value', string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  // The item an earlier try made for the vehicle when putting it on the report then failed: a retry links it, rather
  // than make a second item naming the same vehicle.
  const [made, setMade] = useState<{ vehicleId: string; id: string; recordNumber: number }>();
  const existing = vehicle ? onReport.find((p) => p.vehicleId === vehicle.id) : undefined;
  const madeForVehicle = vehicle && made?.vehicleId === vehicle.id ? made : undefined;
  const recovered = lossRoles.find((r) => r.id === roleId)?.value === VehicleLossTypes.recovered;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const dollars = value.trim();
    const found: typeof errors = {
      vehicle: vehicle ? undefined : 'Choose the vehicle from the index.',
      code: existing || madeForVehicle || code ? undefined : 'Choose what kind of vehicle it is.',
      role: roleId ? undefined : 'Choose stolen or recovered.',
      date: recovered && !date ? 'Enter the date the vehicle was recovered.' : dateIssue(date, dates, false),
      value:
        dollars && (!/^\d+$/.test(dollars) || valueUnknown)
          ? valueUnknown
            ? 'A value cannot be given and unknown.'
            : 'The value is whole dollars, digits only.'
          : undefined,
    };
    setErrors(found);
    if (!vehicle || Object.values(found).some(Boolean)) return;
    setProblem(undefined);
    setSending(true);
    let madeNow = madeForVehicle;
    try {
      let itemId = existing?.propertyItemId ?? madeForVehicle?.id;
      if (!itemId) {
        const created: unknown = await createVehicleProperty(vehicle.id, code);
        if (!created || typeof created !== 'object' || !('id' in created))
          throw new Error('The property item was made but cannot be read.');
        const item = created as { id: string; recordNumber: number };
        madeNow = { vehicleId: vehicle.id, id: item.id, recordNumber: item.recordNumber };
        setMade(madeNow);
        itemId = item.id;
      }
      const result = await linkVehicleProperty(incidentId, {
        propertyItemId: itemId,
        roleId,
        involvedOn: date || null,
        facts: {
          value: dollars ? Number(dollars) : null,
          isValueUnknown: valueUnknown,
          quantity: null,
          valueSourceId: null,
          locationId: null,
          ownerNameId: null,
          remarks: null,
          drugLines: null,
        },
      });
      const role = lossRoles.find((r) => r.id === roleId)?.label ?? 'property';
      await onDone(
        result.linkedToExisting
          ? `Vehicle No. ${vehicle.recordNumber} is already on this report as ${role}. Nothing was changed.`
          : `Vehicle No. ${vehicle.recordNumber} put on the report as ${role}. Its value and other facts are in the Property section.`,
        result.linkedToExisting ? 'info' : 'success',
      );
    } catch (e) {
      setProblem(e);
      if (madeNow)
        setErrors((x) => ({
          ...x,
          vehicle: `Property item No. ${madeNow?.recordNumber} was made for the vehicle but is not on the report: add it from the Property section, or try again here (the same item is used).`,
        }));
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog isOpen title="Add a stolen or recovered vehicle" onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.muted}>
          A stolen or recovered vehicle is property on the report: its loss, value and recovery are reported to NIBRS
          from the Property section, and the vehicle record holds what it is.
        </p>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not add the vehicle as property" />}
        {descriptions.error ? (
          <ProblemMessage error={descriptions.error} action="Could not load the property descriptions" />
        ) : null}
        {roles.error ? <ProblemMessage error={roles.error} action="Could not load the property roles" /> : null}
        {vehicle ? (
          <p className={styles.chosen}>
            <span>
              Vehicle: <strong>{vehicle.title}</strong>
              <span className={styles.muted}> · No. {vehicle.recordNumber}</span>
            </span>
            <Button variant="quiet" onPress={() => setVehicle(undefined)}>
              Choose another vehicle
            </Button>
          </p>
        ) : (
          <VehiclePicker id="incident-property-vehicle-picker" onChoose={setVehicle} error={errors.vehicle} />
        )}
        {vehicle && errors.vehicle && <p className={styles.reviewError}>{errors.vehicle}</p>}
        {existing || madeForVehicle ? (
          <p className={styles.muted}>
            {existing
              ? 'This report already lists the vehicle as property: that item is used again.'
              : `Property item No. ${madeForVehicle?.recordNumber}, made for the vehicle on the last try, is used.`}
          </p>
        ) : (
          <SelectField
            label="Property description"
            isRequired
            placeholder="Choose…"
            options={vehicleDescriptions.map((d) => ({ id: d.value, label: `${d.value} · ${d.label}` }))}
            selectedKey={code}
            onSelectionChange={setCode}
            error={errors.code}
          />
        )}
        <SelectField
          label="Stolen or recovered"
          isRequired
          placeholder="Choose…"
          options={lossRoles.map((r) => ({ id: r.id, label: r.label }))}
          selectedKey={roleId}
          onSelectionChange={setRoleId}
          error={errors.role}
        />
        <TextField
          label={recovered ? 'Date recovered' : 'Date'}
          type="date"
          isRequired={recovered}
          value={date}
          onChange={setDate}
          error={errors.date}
        />
        <TextField
          label="Value (whole dollars)"
          value={value}
          onChange={setValue}
          maxLength={12}
          autoComplete="off"
          error={errors.value}
        />
        <CheckboxField label="Value unknown" isSelected={valueUnknown} onChange={setValueUnknown} />
        <DialogActions sending={sending} label="Add to report" onCancel={onCancel} />
      </form>
    </FormDialog>
  );
}
