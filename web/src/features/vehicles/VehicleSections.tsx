// The vehicle page's dated histories: its plates (D4), the people linked to it (D5) and the agency's status entries
// with what other agencies chose to tell (D6, D7). Plates and person links are part of the shared vehicle and change
// only under its lock (Vehicle.EnsureCanModify), so they are offered while the user edits; a wrong entry is removed
// (kept, with who and when), never deleted. A status entry is the agency's own report fact: it needs no lock, and
// removing one needs vehicle.supervise (D8). Each change is its own request; the server decides and refuses what it
// must, and a refusal is shown as it comes.
import { useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { CalendarX, Plus, Trash2 } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { picklistQuery } from '../../api/lookups';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  VehiclePicklists,
  endPersonLink,
  endPlate,
  linkPerson,
  recordPlate,
  recordStatus,
  removePersonLink,
  removePlate,
  removeStatus,
  vehicleKeys,
  vehicleStatusQuery,
  type Vehicle,
  type VehicleMatchCandidate,
  type VehiclePersonLink,
  type VehiclePlate,
  type VehicleStatusEntry,
} from './api';
import {
  byHistory,
  calendarDate,
  dateRange,
  noticesText,
  personBases,
  personName,
  personRoles,
  plateText,
} from './display';
import { useCodeList } from './VehicleFields';
import { MatchCard } from './VehicleMatches';
import { NamePicker, type ChosenName } from './NamePicker';
import { plateIssues, toPlateRequest, vehicleLimits, type PlateFields } from './vehicleForm';
import { normalizeNumber, plateLimits } from './vin';
import styles from './vehicles.module.css';
import { Dd } from '../../components/Value';
import { typedInCapitals, typedInDigits } from '../../components/keyboardKinds';

/** The limits of a status entry (VehicleStatusEntry). */
const statusLimits = { remarks: 2000, removedReason: 500 } as const;

interface SectionProps {
  vehicle: Vehicle;
  /** The user holds the vehicle's lock: plates and person links may change. */
  editing: boolean;
  canWrite: boolean;
  /** The agency's calendar date (YYYY-MM-DD): no date after it. */
  today: string;
  zone: string;
  clock: string;
}

/** A source report, as the vehicle shows it: a link where the app has the report's screen (D20: only when readable). */
function SourceReport({ type, id }: { type?: string | null; id?: string | null }) {
  if (!type || !id) return null;
  if (type === 'Incident')
    return (
      <Link className="standaloneLink" to="/incidents/$incidentId" params={{ incidentId: id }}>
        An incident
      </Link>
    );
  if (type === 'Arrest')
    return (
      <Link className="standaloneLink" to="/arrests/$arrestId" params={{ arrestId: id }}>
        An arrest
      </Link>
    );
  return <>{type}</>;
}

function Fact({ label, children, mono }: { label: string; children: React.ReactNode; mono?: boolean }) {
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <Dd className={mono ? styles.mono : undefined}>{children}</Dd>
    </div>
  );
}

/** Where the record came from, as a viewer may be told it (D20): who recorded it only to the agency that did. */
function recordedText(
  r: { recordedByYourAgency: boolean; recordedAtUtc?: string | null },
  zone: string,
  clock: string,
) {
  if (!r.recordedByYourAgency) return 'By another agency in your jurisdiction';
  return r.recordedAtUtc
    ? `${formatInstant(utcInstant(r.recordedAtUtc), zone, clock)}, by your agency`
    : 'By your agency';
}

const stateOf = (item: { isRemoved: boolean; isCurrent: boolean }) =>
  item.isRemoved ? 'Removed: entered in error' : item.isCurrent ? 'Current' : 'Ended';

/** "Press Modify to …", said where a change needs the lock the user does not hold. */
function LockHint({ what }: { what: string }) {
  return <p className={styles.muted}>Press Modify to {what}.</p>;
}

// Plates.

export function PlatesSection({ vehicle, editing, canWrite, today, zone, clock }: SectionProps) {
  const queryClient = useQueryClient();
  const [adding, setAdding] = useState(false);
  const [ending, setEnding] = useState<VehiclePlate>();
  const [removing, setRemoving] = useState<VehiclePlate>();
  const [done, setDone] = useState<{ text: string; crossReferences?: VehicleMatchCandidate[] }>();
  const [error, setError] = useState<unknown>();
  const addButton = useRef<HTMLButtonElement>(null);
  const plates = byHistory(vehicle.plates);
  const mayChange = editing && canWrite;

  const changed = async (text: string, crossReferences?: VehicleMatchCandidate[]) => {
    await queryClient.invalidateQueries({ queryKey: vehicleKeys.detail(vehicle.id) });
    await queryClient.invalidateQueries({ queryKey: ['vehicles', 'list'] });
    setDone({ text, crossReferences });
  };

  const remove = async () => {
    const plate = removing;
    setRemoving(undefined);
    if (!plate) return;
    setError(undefined);
    try {
      await removePlate(vehicle.id, plate.id);
      await changed(`Plate ${plate.number} removed as entered in error.`);
    } catch (e) {
      setError(e);
    }
  };

  return (
    <section className={styles.card} aria-labelledby="vehicle-plates">
      <h2 id="vehicle-plates" tabIndex={-1} className={styles.cardTitle}>
        Plates
      </h2>
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done.text}
          {done.crossReferences && done.crossReferences.length > 0 && (
            <>
              {' '}
              The plate is also on {done.crossReferences.length === 1 ? 'another vehicle' : 'other vehicles'}: end it
              there if it has moved.
              <ul className={styles.matches}>
                {done.crossReferences.map((c) => (
                  <MatchCard key={c.vehicleId} candidate={c} />
                ))}
              </ul>
            </>
          )}
        </StatusMessage>
      )}
      {error !== undefined && (
        <ProblemMessage error={error} action="Could not change the plate" onDismiss={() => setError(undefined)} />
      )}
      {plates.length === 0 ? (
        <p className={styles.muted}>No plate recorded.</p>
      ) : (
        <ul className={styles.entries} aria-labelledby="vehicle-plates">
          {plates.map((p) => (
            <li key={p.id} className={`${styles.entry} ${p.isRemoved ? styles.removed : ''}`}>
              <div className={styles.entryHead}>
                <h3 className={`${styles.entryTitle} ${styles.mono}`}>
                  {plateText(p.number, p.stateLabel || p.stateCode)}
                </h3>
                <span className={styles.badge}>{stateOf(p)}</span>
              </div>
              <dl className={styles.facts}>
                <Fact label="Plate type">{p.plateTypeLabel || p.plateTypeCode || 'Not recorded'}</Fact>
                <Fact label="Expires">
                  {p.isNonExpiring ? 'Does not expire' : p.expiryYear ? String(p.expiryYear) : 'Not recorded'}
                </Fact>
                <Fact label="Dates">{dateRange(p.fromDate, p.toDate) ?? 'Not recorded'}</Fact>
                <Fact label="Recorded">{recordedText(p, zone, clock)}</Fact>
                {p.sourceOwnerType && p.sourceOwnerId && (
                  <Fact label="Seen on">
                    <SourceReport type={p.sourceOwnerType} id={p.sourceOwnerId} />
                  </Fact>
                )}
              </dl>
              {mayChange && !p.isRemoved && (
                <div className={styles.formActions}>
                  {p.isCurrent && !p.toDate && (
                    <Button onPress={() => setEnding(p)}>
                      <CalendarX aria-hidden="true" />
                      End plate {p.number}
                    </Button>
                  )}
                  <Button variant="quiet" onPress={() => setRemoving(p)}>
                    <Trash2 aria-hidden="true" />
                    Remove plate {p.number} (entered in error)
                  </Button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
      {mayChange ? (
        <div className={styles.formActions}>
          <Button ref={addButton} onPress={() => setAdding(true)}>
            <Plus aria-hidden="true" />
            Record a plate
          </Button>
        </div>
      ) : (
        canWrite && <LockHint what="record, end or remove a plate" />
      )}
      {adding && (
        <PlateDialog
          vehicleId={vehicle.id}
          today={today}
          onCancel={() => setAdding(false)}
          onRecorded={async (number, crossReferences) => {
            setAdding(false);
            await changed(`Plate ${number} recorded.`, crossReferences);
          }}
        />
      )}
      {ending && (
        <EndDateDialog
          title={`End plate ${ending.number}`}
          label="The day the plate came off"
          today={today}
          from={calendarDate(ending.fromDate)}
          onCancel={() => setEnding(undefined)}
          onSend={(date) => endPlate(vehicle.id, ending.id, date)}
          onDone={async () => {
            const number = ending.number;
            setEnding(undefined);
            await changed(`Plate ${number} ended.`);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={removing !== undefined}
        title={`Remove plate ${removing?.number ?? ''}?`}
        confirmLabel="Remove"
        onCancel={() => setRemoving(undefined)}
        onConfirm={() => void remove()}
      >
        For a plate entered in error. It is kept, with who removed it and when, but no longer counts for search,
        matching or the current plate. A plate that came off the vehicle is ended instead.
      </ConfirmDialog>
    </section>
  );
}

function PlateDialog({
  vehicleId,
  today,
  onCancel,
  onRecorded,
}: {
  vehicleId: string;
  today: string;
  onCancel: () => void;
  onRecorded: (number: string, crossReferences: VehicleMatchCandidate[]) => Promise<void>;
}) {
  const [values, setValues] = useState<PlateFields & { plateTypeCode: string; fromDate: string; toDate: string }>({
    number: '',
    stateCode: '',
    stateUnknown: false,
    expiryYear: '',
    nonExpiring: false,
    plateTypeCode: '',
    fromDate: '',
    toDate: '',
  });
  const [errors, setErrors] = useState<Partial<Record<string, string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const states = useCodeList(VehiclePicklists.state);
  const types = useCodeList(VehiclePicklists.plateType);
  const set = (change: Partial<typeof values>) => setValues((v) => ({ ...v, ...change }));

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found: Record<string, string> = Object.fromEntries(plateIssues(values));
    if (values.fromDate && values.fromDate > today) found.fromDate = 'The date cannot be after today.';
    if (values.toDate && values.toDate > today) found.toDate = 'The date cannot be after today.';
    if (values.fromDate && values.toDate && values.toDate < values.fromDate)
      found.toDate = 'A plate cannot come off before it went on.';
    setErrors(found);
    if (Object.keys(found).length > 0) return;
    setProblem(undefined);
    setSending(true);
    try {
      const result = await recordPlate(
        vehicleId,
        toPlateRequest(values, { fromDate: values.fromDate, toDate: values.toDate }),
      );
      await onRecorded(normalizeNumber(values.number) ?? values.number, result.crossReferences);
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
        const fields: Record<string, string> = {};
        for (const [name, messages] of Object.entries(e.problem.errors ?? {})) {
          const key = (name.split('.').pop() ?? name).replace(/^./, (c) => c.toLowerCase());
          fields[key] = messages.join(' ');
        }
        setErrors(fields);
        if (Object.keys(fields).length === 0) setProblem(e);
      } else setProblem(e);
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog isOpen title="Record a plate" onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not record the plate" />}
        <TextField
          label="Plate number"
          {...typedInCapitals}
          isRequired
          // The dialog opens to ask for the plate (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          mono
          autoComplete="off"
          maxLength={plateLimits.asTyped}
          value={values.number}
          onChange={(number) => set({ number })}
          description={`Up to ${plateLimits.max} letters and digits, as NCIC takes it.`}
          error={errors.number}
        />
        {states.typed ? (
          <TextField
            label="State"
            value={values.stateCode}
            onChange={(stateCode) => set({ stateCode: stateCode.toUpperCase() })}
            maxLength={10}
            autoComplete="off"
            description="The US postal code (TX)."
            {...typedInCapitals}
            error={errors.stateCode}
          />
        ) : (
          <SelectField
            label="State"
            placeholder="Choose…"
            options={[
              { id: '', label: 'Not set' },
              ...(states.items ?? []).map((s) => ({ id: s.value, label: `${s.value} · ${s.label}` })),
            ]}
            selectedKey={values.stateCode}
            onSelectionChange={(stateCode) => set({ stateCode })}
            error={errors.stateCode}
          />
        )}
        <CheckboxField
          label="State unknown"
          isSelected={values.stateUnknown}
          onChange={(stateUnknown) => set({ stateUnknown })}
        />
        <TextField
          label="Expiry year"
          {...typedInDigits}
          maxLength={4}
          autoComplete="off"
          value={values.expiryYear}
          onChange={(expiryYear) => set({ expiryYear })}
          error={errors.expiryYear}
        />
        <CheckboxField
          label="Does not expire"
          isSelected={values.nonExpiring}
          onChange={(nonExpiring) => set({ nonExpiring })}
        />
        {types.typed ? (
          <TextField
            label="Plate type"
            {...typedInCapitals}
            mono
            value={values.plateTypeCode}
            onChange={(plateTypeCode) => set({ plateTypeCode: plateTypeCode.toUpperCase() })}
            maxLength={vehicleLimits.code}
            autoComplete="off"
            description="The NCIC plate type (LIT) code."
            error={errors.plateTypeCode}
          />
        ) : (
          <SelectField
            label="Plate type"
            placeholder="Choose…"
            options={[
              { id: '', label: 'Not set' },
              ...(types.items ?? []).map((t) => ({ id: t.value, label: `${t.value} · ${t.label}` })),
            ]}
            selectedKey={values.plateTypeCode}
            onSelectionChange={(plateTypeCode) => set({ plateTypeCode })}
            error={errors.plateTypeCode}
          />
        )}
        <TextField
          label="On the vehicle from"
          type="date"
          value={values.fromDate}
          onChange={(fromDate) => set({ fromDate })}
          error={errors.fromDate}
        />
        <TextField
          label="Came off on"
          type="date"
          value={values.toDate}
          onChange={(toDate) => set({ toDate })}
          description="Only for a plate the vehicle no longer carries."
          error={errors.toDate}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            {sending ? 'Recording…' : 'Record plate'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

/** Asks for one date, the day something ended: a plate came off, a person stopped holding a role. */
function EndDateDialog({
  title,
  label,
  today,
  from,
  onCancel,
  onSend,
  onDone,
}: {
  title: string;
  label: string;
  today: string;
  /** The day it began, if recorded: the end cannot be before it. */
  from: string;
  onCancel: () => void;
  onSend: (date: string) => Promise<unknown>;
  onDone: () => Promise<void>;
}) {
  const [date, setDate] = useState(today);
  const [error, setError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const issue = !date
      ? 'Enter the date.'
      : date > today
        ? 'The date cannot be after today.'
        : from && date < from
          ? 'It cannot end before it began.'
          : undefined;
    setError(issue);
    if (issue) return;
    setProblem(undefined);
    setSending(true);
    try {
      await onSend(date);
      await onDone();
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation)
        setError(
          Object.values(e.problem.errors ?? {})
            .flat()
            .join(' ') || e.problem.detail,
        );
      else setProblem(e);
    } finally {
      setSending(false);
    }
  };
  return (
    <FormDialog isOpen title={title} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not record the date" />}
        <TextField
          label={label}
          type="date"
          isRequired
          // The dialog opens to ask for the date (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          value={date}
          onChange={setDate}
          error={error}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            Save the date
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

// People linked to the vehicle.

/** A role's label: the viewer's VehiclePersonRole picklist item with that value, else the fixed role's words. */
function useRoleLabel() {
  const { items } = useCodeList(VehiclePicklists.personRole);
  return (role: string, serverLabel?: string | null) =>
    items?.find((i) => i.value === role)?.label ?? serverLabel ?? personRoles.find((r) => r.id === role)?.label ?? role;
}

/**
 * The people linked to the vehicle: the registered owner, a lienholder, a lessee, a known user. The server sends them
 * only with name.read (`personLinks` null otherwise); the page then leaves this section out, never shows it empty.
 */
export function OwnersSection({
  vehicle,
  links,
  editing,
  canWrite,
  today,
  zone,
  clock,
}: SectionProps & { links: VehiclePersonLink[] }) {
  const queryClient = useQueryClient();
  const roleLabel = useRoleLabel();
  const [adding, setAdding] = useState(false);
  const [ending, setEnding] = useState<VehiclePersonLink>();
  const [removing, setRemoving] = useState<VehiclePersonLink>();
  const [done, setDone] = useState<string>();
  const [error, setError] = useState<unknown>();
  const mayChange = editing && canWrite;
  const sorted = byHistory(links);

  const changed = async (text: string) => {
    await queryClient.invalidateQueries({ queryKey: vehicleKeys.detail(vehicle.id) });
    setDone(text);
  };
  const remove = async () => {
    const link = removing;
    setRemoving(undefined);
    if (!link) return;
    setError(undefined);
    try {
      await removePersonLink(vehicle.id, link.id);
      await changed(`${personName(link)} removed as entered in error.`);
    } catch (e) {
      setError(e);
    }
  };

  return (
    <section className={styles.card} aria-labelledby="vehicle-people">
      <h2 id="vehicle-people" tabIndex={-1} className={styles.cardTitle}>
        Owners and people
      </h2>
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {error !== undefined && (
        <ProblemMessage error={error} action="Could not change the person link" onDismiss={() => setError(undefined)} />
      )}
      {sorted.length === 0 ? (
        <p className={styles.muted}>No owner or other person is listed for this vehicle.</p>
      ) : (
        <ul className={styles.entries} aria-labelledby="vehicle-people">
          {sorted.map((l) => (
            <li key={l.id} className={`${styles.entry} ${l.isRemoved ? styles.removed : ''}`}>
              <div className={styles.entryHead}>
                <h3 className={styles.entryTitle}>
                  <Link to="/names/$nameId" params={{ nameId: l.nameId }}>
                    {personName(l)}
                  </Link>
                  {l.nameRecordNumber != null && <span className={styles.muted}> · No. {l.nameRecordNumber}</span>}
                </h3>
                <span className={styles.badge}>{roleLabel(l.role, l.roleLabel)}</span>
                <span className={styles.badge}>{stateOf(l)}</span>
              </div>
              {l.mergedIntoNameRecordNumber != null && (
                <p className={styles.muted}>
                  This name was merged into No. {l.mergedIntoNameRecordNumber}; the link moved with the merge.
                </p>
              )}
              <dl className={styles.facts}>
                <Fact label="Rests on">{l.basisLabel || personBases.find((b) => b.id === l.basis)?.label}</Fact>
                <Fact label="Dates">{dateRange(l.fromDate, l.toDate) ?? 'Not recorded'}</Fact>
                <Fact label="Recorded">{recordedText(l, zone, clock)}</Fact>
                {l.sourceOwnerType && l.sourceOwnerId && (
                  <Fact label="From">
                    <SourceReport type={l.sourceOwnerType} id={l.sourceOwnerId} />
                  </Fact>
                )}
              </dl>
              {mayChange && !l.isRemoved && (
                <div className={styles.formActions}>
                  {l.isCurrent && !l.toDate && (
                    <Button onPress={() => setEnding(l)}>
                      <CalendarX aria-hidden="true" />
                      End the link to {personName(l)}
                    </Button>
                  )}
                  <Button variant="quiet" onPress={() => setRemoving(l)}>
                    <Trash2 aria-hidden="true" />
                    Remove the link to {personName(l)} (entered in error)
                  </Button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
      {mayChange ? (
        <div className={styles.formActions}>
          <Button onPress={() => setAdding(true)}>
            <Plus aria-hidden="true" />
            Link a person
          </Button>
        </div>
      ) : (
        canWrite && <LockHint what="link a person, or end or remove a link" />
      )}
      {adding && (
        <LinkPersonDialog
          vehicleId={vehicle.id}
          today={today}
          onCancel={() => setAdding(false)}
          onLinked={async (name) => {
            setAdding(false);
            await changed(`${name} linked.`);
          }}
        />
      )}
      {ending && (
        <EndDateDialog
          title={`End the link to ${personName(ending)}`}
          label="The day they stopped holding the role"
          today={today}
          from={calendarDate(ending.fromDate)}
          onCancel={() => setEnding(undefined)}
          onSend={(date) => endPersonLink(vehicle.id, ending.id, date)}
          onDone={async () => {
            const name = personName(ending);
            setEnding(undefined);
            await changed(`The link to ${name} ended.`);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={removing !== undefined}
        title={`Remove the link to ${removing ? personName(removing) : ''}?`}
        confirmLabel="Remove"
        onCancel={() => setRemoving(undefined)}
        onConfirm={() => void remove()}
      >
        For a link entered in error. It is kept, with who removed it and when. A person who no longer holds the role is
        ended instead, so the history stays.
      </ConfirmDialog>
    </section>
  );
}

function LinkPersonDialog({
  vehicleId,
  today,
  onCancel,
  onLinked,
}: {
  vehicleId: string;
  today: string;
  onCancel: () => void;
  onLinked: (name: string) => Promise<void>;
}) {
  const roleLabel = useRoleLabel();
  const [person, setPerson] = useState<ChosenName>();
  const [role, setRole] = useState<string>('RegisteredOwner');
  // No default: the basis says whether the link came from motor vehicle records (D5, a records release reads it), so a
  // clerk chooses it rather than leave a guess standing.
  const [basis, setBasis] = useState<string>('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [errors, setErrors] = useState<Partial<Record<'person' | 'basis' | 'fromDate' | 'toDate', string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found: typeof errors = {};
    if (!person) found.person = 'Choose the person from the name index.';
    if (!basis) found.basis = 'Say what the link rests on.';
    if (fromDate && fromDate > today) found.fromDate = 'The date cannot be after today.';
    if (toDate && toDate > today) found.toDate = 'The date cannot be after today.';
    if (fromDate && toDate && toDate < fromDate) found.toDate = 'A person link cannot end before it began.';
    setErrors(found);
    if (!person || Object.keys(found).length > 0) return;
    setProblem(undefined);
    setSending(true);
    try {
      await linkPerson(vehicleId, {
        nameId: person.id,
        role,
        basis,
        fromDate: fromDate || null,
        toDate: toDate || null,
        sourceOwnerType: null,
        sourceOwnerId: null,
      });
      await onLinked(person.label);
    } catch (e) {
      setProblem(e);
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog isOpen title="Link a person to the vehicle" onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not link the person" />}
        <NamePicker
          id="vehicle-person-search"
          label="Person"
          isRequired
          value={person}
          onChange={setPerson}
          removeLabel="Choose someone else"
          error={errors.person}
        />
        <SelectField
          label="Role"
          isRequired
          options={personRoles.map((r) => ({ id: r.id, label: roleLabel(r.id) }))}
          selectedKey={role}
          onSelectionChange={setRole}
          help="A driver or passenger on one report is that report's fact, not a link on the vehicle."
        />
        <SelectField
          label="Rests on"
          isRequired
          placeholder="Choose…"
          options={personBases.map((b) => ({ id: b.id, label: b.label }))}
          selectedKey={basis}
          onSelectionChange={setBasis}
          help="Choose a state registration or title record only for what came from motor vehicle records."
          error={errors.basis}
        />
        <TextField label="From" type="date" value={fromDate} onChange={setFromDate} error={errors.fromDate} />
        <TextField
          label="Until"
          type="date"
          value={toDate}
          onChange={setToDate}
          description="Only for a role the person no longer holds."
          error={errors.toDate}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            Link person
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

// Status.

/**
 * The agency's status entries on the vehicle (stolen, recovered, towed, impounded, evidence, released) and what other
 * agencies chose to tell of theirs (D7: the status and the agency's name, never a date or a report). Recording one
 * needs no lock; the statuses the agency supervises need vehicle.supervise (the server says so); removing any needs
 * vehicle.supervise (D8).
 */
export function StatusSection({ vehicle, canWrite, today, zone, clock }: Omit<SectionProps, 'editing'>) {
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const { data, error } = useQuery(vehicleStatusQuery(vehicle.id));
  const canSupervise = hasPermission(user, Permissions.vehicleSupervise);
  const canReadPicklists = hasPermission(user, Permissions.picklistRead);
  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<VehicleStatusEntry>();
  const [done, setDone] = useState<string>();
  const notices = data ? noticesText(data.notices) : undefined;
  const entries = data?.entries ?? [];

  const changed = async (text: string) => {
    await queryClient.invalidateQueries({ queryKey: vehicleKeys.status(vehicle.id) });
    await queryClient.invalidateQueries({ queryKey: vehicleKeys.detail(vehicle.id) });
    setDone(text);
  };

  return (
    <section className={styles.card} aria-labelledby="vehicle-status">
      <h2 id="vehicle-status" tabIndex={-1} className={styles.cardTitle}>
        Status
      </h2>
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {error ? <ProblemMessage error={error} action="Could not load the status history" /> : null}
      {!error && !data && (
        <p aria-busy="true" className={styles.muted}>
          Loading…
        </p>
      )}
      {notices && (
        <p>
          <strong>Other agencies:</strong> {notices}. Contact them before you act on it; the authoritative stolen check
          is the NCIC and state files.
        </p>
      )}
      {data && entries.length === 0 && <p className={styles.muted}>Your agency has recorded no status.</p>}
      {entries.length > 0 && (
        <ul className={styles.entries} aria-labelledby="vehicle-status">
          {entries.map((s) => (
            <li key={s.id} className={`${styles.entry} ${s.isRemoved ? styles.removed : ''}`}>
              <div className={styles.entryHead}>
                <h3 className={styles.entryTitle}>{s.statusLabel || s.status || 'Status not in your list'}</h3>
                <span className={styles.muted}>{calendarDate(s.effectiveDate)}</span>
                {s.isRemoved && <span className={styles.badge}>Removed: entered in error</span>}
              </div>
              <dl className={styles.facts}>
                <Fact label="Recorded">
                  {`${formatInstant(utcInstant(s.recordedAtUtc), zone, clock)}${s.recordedByUserId === user.userId ? ', by you' : ''}`}
                </Fact>
                {s.sourceOwnerType && s.sourceOwnerId && (
                  <Fact label="On">
                    <SourceReport type={s.sourceOwnerType} id={s.sourceOwnerId} />
                  </Fact>
                )}
                {s.remarks && (
                  <div className={`${styles.fact} ${styles.factWide}`}>
                    <dt>Remarks</dt>
                    <Dd className={styles.prewrap}>{s.remarks}</Dd>
                  </div>
                )}
                {s.isRemoved && (
                  <div className={`${styles.fact} ${styles.factWide}`}>
                    <dt>Removed</dt>
                    <Dd>
                      {s.removedAtUtc ? formatInstant(utcInstant(s.removedAtUtc), zone, clock) : ''}
                      {s.removedReason ? `: ${s.removedReason}` : ''}
                    </Dd>
                  </div>
                )}
              </dl>
              {canSupervise && !s.isRemoved && (
                <div className={styles.formActions}>
                  <Button variant="quiet" onPress={() => setRemoving(s)}>
                    <Trash2 aria-hidden="true" />
                    Remove {s.statusLabel || 'status'} of {calendarDate(s.effectiveDate)} (entered in error)
                  </Button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
      {canWrite &&
        (canReadPicklists ? (
          <div className={styles.formActions}>
            <Button onPress={() => setAdding(true)}>
              <Plus aria-hidden="true" />
              Record a status
            </Button>
          </div>
        ) : (
          <p className={styles.muted}>
            Your role cannot read the agency&apos;s picklists, so no status can be chosen here.
          </p>
        ))}
      {adding && (
        <StatusDialog
          vehicleId={vehicle.id}
          today={today}
          onCancel={() => setAdding(false)}
          onRecorded={async (label) => {
            setAdding(false);
            await changed(`${label} recorded.`);
          }}
        />
      )}
      {removing && (
        <RemoveStatusDialog
          entry={removing}
          onCancel={() => setRemoving(undefined)}
          onSend={(reason) => removeStatus(vehicle.id, removing.id, reason)}
          onDone={async () => {
            const label = removing.statusLabel || 'Status';
            setRemoving(undefined);
            await changed(`${label} removed as entered in error.`);
          }}
        />
      )}
    </section>
  );
}

function StatusDialog({
  vehicleId,
  today,
  onCancel,
  onRecorded,
}: {
  vehicleId: string;
  today: string;
  onCancel: () => void;
  onRecorded: (label: string) => Promise<void>;
}) {
  const { data: statuses, error: listError } = useQuery(picklistQuery(VehiclePicklists.status));
  const [statusId, setStatusId] = useState('');
  const [date, setDate] = useState(today);
  const [remarks, setRemarks] = useState('');
  const [errors, setErrors] = useState<Partial<Record<'status' | 'date', string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found: typeof errors = {};
    if (!statusId) found.status = 'Choose the status.';
    if (!date) found.date = 'Enter the date it took effect.';
    else if (date > today) found.date = 'The date cannot be after today.';
    setErrors(found);
    if (Object.keys(found).length > 0) return;
    setProblem(undefined);
    setSending(true);
    try {
      await recordStatus(vehicleId, {
        statusId,
        effectiveDate: date,
        remarks: remarks.trim() || null,
        sourceOwnerType: null,
        sourceOwnerId: null,
      });
      await onRecorded(statuses?.find((s) => s.id === statusId)?.label ?? 'Status');
    } catch (e) {
      setProblem(e);
    } finally {
      setSending(false);
    }
  };
  return (
    <FormDialog isOpen title="Record a status" onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not record the status" />}
        {listError ? <ProblemMessage error={listError} action="Could not load the statuses" /> : null}
        <SelectField
          label="Status"
          isRequired
          placeholder="Choose…"
          options={(statuses ?? []).map((s) => ({ id: s.id, label: s.label }))}
          selectedKey={statusId}
          onSelectionChange={setStatusId}
          description="Your agency may need a supervisor to record some statuses (a release, by default)."
          error={errors.status}
        />
        <TextField label="Took effect on" type="date" isRequired value={date} onChange={setDate} error={errors.date} />
        <TextField
          label="Remarks"
          multiline
          rows={3}
          maxLength={statusLimits.remarks}
          value={remarks}
          onChange={setRemarks}
          description="Seen by your agency only. Other agencies see at most the status and your agency's name."
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            Record status
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

function RemoveStatusDialog({
  entry,
  onCancel,
  onSend,
  onDone,
}: {
  entry: VehicleStatusEntry;
  onCancel: () => void;
  onSend: (reason: string) => Promise<unknown>;
  onDone: () => Promise<void>;
}) {
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    if (!reason.trim()) {
      setError('Give the reason the status was entered in error.');
      return;
    }
    setError(undefined);
    setProblem(undefined);
    setSending(true);
    try {
      await onSend(reason.trim());
      await onDone();
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation)
        setError(
          Object.values(e.problem.errors ?? {})
            .flat()
            .join(' ') || e.problem.detail,
        );
      else setProblem(e);
    } finally {
      setSending(false);
    }
  };
  return (
    <FormDialog
      isOpen
      title={`Remove ${entry.statusLabel || 'status'} of ${calendarDate(entry.effectiveDate)}?`}
      onCancel={onCancel}
    >
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not remove the status" />}
        <p>
          The entry is kept, with who removed it, when and why, but no longer counts as the vehicle&apos;s status.
          Removing a status rewrites the vehicle&apos;s history, so it needs a supervisor.
        </p>
        <TextField
          label="Why it was entered in error"
          isRequired
          multiline
          rows={2}
          // The dialog opens to ask for the reason (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          maxLength={statusLimits.removedReason}
          value={reason}
          onChange={setReason}
          error={error}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="danger" type="submit" isDisabled={sending}>
            Remove status
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
