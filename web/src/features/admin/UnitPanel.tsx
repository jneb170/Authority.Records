// The selected unit's panel on the units screen (roadmap 1.3R, PR 2): its details; change, move, deactivate and
// reactivate (admin.org); its default restriction, shown only to a holder of record.restrict and offered only in the
// categories they hold (the server needs both, D37); and who is assigned to it on an agency-local date. Every refusal is
// shown as the server words it: a unit still in use, a name taken, a move refused to someone assigned to the unit.
import { useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ArrowRightLeft, Pencil, Power, PowerOff } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  deactivateUnit,
  reactivateUnit,
  setUnitDefaultRestriction,
  unitMembersQuery,
  type OrgUnit,
  type UnitMember,
} from './api';
import { formatDate, isCalendarDate, todayIn } from './dates';
import {
  checkRestriction,
  limits,
  restrictionCategories,
  serverErrors,
  toDefaultRestriction,
  type FieldErrors,
  type RestrictionValues,
} from './structureForms';
import { UnitDialog, type UnitDialogMode } from './UnitDialog';
import { describeUnit, unitPath } from './unitTree';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import styles from './admin.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { Dd } from '../../components/Value';

export function UnitPanel({
  unit,
  units,
  onChanged,
  onStarted,
  onRefused,
}: {
  unit: OrgUnit;
  units: readonly OrgUnit[];
  /** A change is under way: an earlier success notice no longer stands beside what it may answer. */
  onStarted: () => void;
  /** After a change: the units are read again and the notice shown. */
  onChanged: (notice: string) => Promise<void>;
  /** After a refusal: the units are read again, so the next try starts from what the unit is now. */
  onRefused: () => void;
}) {
  const user = useCurrentUser();
  const [dialog, setDialog] = useState<UnitDialogMode>();
  // The refusal and what was asked: the units are read again after it, so the unit's state may have changed since.
  const [problem, setProblem] = useState<{ error: unknown; deactivating: boolean }>();
  const [busy, setBusy] = useState(false);
  const headingId = `unit-${unit.id}-heading`;

  const toggle = async () => {
    if (busy) return;
    const deactivating = unit.isActive;
    setBusy(true);
    setProblem(undefined);
    onStarted();
    try {
      await (deactivating ? deactivateUnit(unit.id) : reactivateUnit(unit.id));
      await onChanged(
        deactivating
          ? `${unit.name} is deactivated: it keeps its history, and takes no new people or units.`
          : `${unit.name} is active again.`,
      );
    } catch (e) {
      setProblem({ error: e, deactivating });
      onRefused();
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className={styles.panel} aria-labelledby={headingId}>
      <h2 id={headingId} className={styles.panelTitle}>
        {unit.name}
      </h2>
      <dl className={styles.facts}>
        <dt>Kind</dt>
        <Dd>{describeUnit(unit)}</Dd>
        <dt>Code</dt>
        <Dd standIn={!unit.code}>{unit.code ?? 'None'}</Dd>
        <dt>Under</dt>
        <Dd>{unit.parentId ? unitPath(units, unit.parentId) : 'The top of the structure'}</Dd>
        <dt>State</dt>
        <Dd>{unit.isActive ? 'Active' : 'Inactive'}</Dd>
        <dt>Records it owns</dt>
        <Dd>{unit.defaultRestriction ? `${unit.defaultRestriction} from their creation` : 'No restriction from their creation'}</Dd>
      </dl>
      <div className={styles.actions}>
        <Button onPress={() => setDialog({ kind: 'details', unit })}>
          <Pencil aria-hidden="true" />
          Change details
        </Button>
        <Button onPress={() => setDialog({ kind: 'move', unit })}>
          <ArrowRightLeft aria-hidden="true" />
          Move
        </Button>
        <Button onPress={() => void toggle()} isPending={busy}>
          {unit.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
          {unit.isActive ? 'Deactivate' : 'Reactivate'}
        </Button>
      </div>
      {problem && (
        <ProblemMessage
          error={problem.error}
          action={problem.deactivating ? 'Could not deactivate the unit' : 'Could not reactivate the unit'}
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {hasPermission(user, Permissions.recordRestrict) && (
        <DefaultRestriction key={`${unit.id}-${unit.version}`} unit={unit} onStarted={onStarted} onChanged={onChanged} />
      )}
      <UnitMembers unit={unit} />
      {dialog && (
        <UnitDialog
          mode={dialog}
          units={units}
          onCancel={() => setDialog(undefined)}
          onStarted={onStarted}
          onRefused={onRefused}
          onSaved={async (_, name) => {
            const moved = dialog.kind === 'move';
            setDialog(undefined);
            await onChanged(moved ? `${name} is moved, with the units beneath it.` : `${name} is saved.`);
          }}
        />
      )}
    </section>
  );
}

const NONE = 'none';
const categoryPermission: Record<string, string> = {
  Sensitive: Permissions.restrictedSensitive,
  Internal: Permissions.restrictedInternal,
};

/**
 * The restriction the unit's new incidents, arrests, citations and field contacts carry from their creation. Setting, changing or
 * clearing it needs record.restrict and the permission of each category it sets or lifts, so only those are offered;
 * a reason is required either way, and records already created keep what they carry.
 */
function DefaultRestriction({
  unit,
  onStarted,
  onChanged,
}: {
  unit: OrgUnit;
  onStarted: () => void;
  onChanged: (notice: string) => Promise<void>;
}) {
  const user = useCurrentUser();
  const current = unit.defaultRestriction ?? '';
  const held = restrictionCategories.filter((c) => hasPermission(user, categoryPermission[c] ?? ''));
  const [values, setValues] = useState<RestrictionValues>({ category: current, reason: '' });
  const [errors, setErrors] = useState<FieldErrors<keyof RestrictionValues>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const restrictionFields = { category: 'category', reason: 'reason' } as Record<string, keyof RestrictionValues>;
  const server = serverErrors(problem, restrictionFields);
  const headingId = `unit-${unit.id}-restriction`;
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  // A reason typed or another category chosen counts as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(values.reason !== '' || values.category !== current);

  if (current && !held.some((c) => c === current))
    return (
      <section className={styles.subsection} aria-labelledby={headingId}>
        <h3 id={headingId}>Default restriction</h3>
        <p className={styles.note}>
          Its records are {current} from their creation. Only a holder of the permission for {current} records can change
          or clear that.
        </p>
      </section>
    );
  if (!current && held.length === 0)
    return (
      <section className={styles.subsection} aria-labelledby={headingId}>
        <h3 id={headingId}>Default restriction</h3>
        <p className={styles.note}>
          Its records carry no restriction from their creation. Setting one needs the permission for Sensitive or
          Internal records as well.
        </p>
      </section>
    );

  const options = [
    { id: NONE, label: 'No restriction' },
    ...held.map((c) => ({ id: c, label: `${c} from their creation` })),
  ];

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkRestriction(values);
    // Clearing what is not set changes nothing on the server: say so rather than report a change.
    if (!values.category && !current) found.category = 'Its records already carry no restriction. Choose one to set.';
    setErrors(found);
    if (Object.keys(found).length) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    onStarted();
    try {
      await setUnitDefaultRestriction(unit.id, toDefaultRestriction(values));
      await onChanged(
        values.category
          ? `${unit.name}'s new records are ${values.category} from their creation.`
          : `${unit.name}'s new records carry no restriction from their creation.`,
      );
    } catch (err) {
      setProblem(err);
      if (Object.keys(serverErrors(err, restrictionFields)?.fields ?? {}).length) focusFirstInvalid();
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className={styles.subsection} aria-labelledby={headingId}>
      <h3 id={headingId}>Default restriction</h3>
      <p className={styles.note}>
        Incidents, arrests, citations and field contacts created afterwards with this unit as their owning unit carry it,
        with the unit on their access list. Records already created keep what they carry.
      </p>
      <form
        ref={formRef}
        onSubmit={(e) => void submit(e)}
        noValidate
        className={styles.inlineForm}
        aria-labelledby={headingId}
      >
        <SelectField
          label="Its new records are"
          options={options}
          selectedKey={values.category || NONE}
          onSelectionChange={(key) => setValues((v) => ({ ...v, category: key === NONE ? '' : key }))}
          error={errors.category ?? server?.fields.category}
        />
        <TextField
          label="Reason"
          isRequired
          description="Kept in the audit trail and on each record it restricts."
          value={values.reason}
          onChange={(reason) => setValues((v) => ({ ...v, reason }))}
          maxLength={limits.reason}
          error={errors.reason ?? server?.fields.reason}
        />
        {server && server.other.length > 0 && (
          <StatusMessage kind="error" title="Could not set the default restriction">
            {server.other.map((m) => (
              <p key={m}>{m}</p>
            ))}
          </StatusMessage>
        )}
        {problem !== undefined && !server && (
          <ProblemMessage error={problem} action="Could not set the default restriction" onDismiss={() => setProblem(undefined)} />
        )}
        <div className={styles.actions}>
          <Button type="submit" isPending={busy}>
            Save the default restriction
          </Button>
        </div>
      </form>
    </section>
  );
}

const positionName = (position: number) => (position === 1 ? 'Supervisor' : 'Member');
const kindOfAssignment = (kind: number) => (kind === 1 ? 'Temporary' : 'Primary');

/** Who is assigned to the unit on a date: the agency's today unless another is chosen, units beneath it when asked. */
function UnitMembers({ unit }: { unit: OrgUnit }) {
  const settings = useAgencySettings();
  const headingId = `unit-${unit.id}-members`;
  return (
    <section className={styles.subsection} aria-labelledby={headingId}>
      <h3 id={headingId}>Members on a date</h3>
      {settings.error ? (
        <ProblemMessage error={settings.error} action="Could not read the agency's time zone" />
      ) : !settings.data ? (
        <p role="status">Loading the agency's date…</p>
      ) : (
        <MembersOn unit={unit} today={todayIn(settings.data.timeZoneId)} />
      )}
    </section>
  );
}

function MembersOn({ unit, today }: { unit: OrgUnit; today: string }) {
  const [on, setOn] = useState(today);
  const [beneath, setBeneath] = useState(false);
  const valid = isCalendarDate(on);
  const members = useQuery({ ...unitMembersQuery(unit.id, on, beneath), enabled: valid });

  return (
    <>
      <div className={styles.inlineForm}>
        <TextField
          label="On"
          type="date"
          description="A date in the agency's time zone."
          help="An assignment's end date is its last day."
          value={on}
          onChange={setOn}
          error={on && !valid ? 'Enter a date.' : undefined}
        />
        <CheckboxField label="Include the units beneath it" isSelected={beneath} onChange={setBeneath} />
      </div>
      {!valid ? (
        <p className={styles.note}>Choose a date to see who is assigned.</p>
      ) : members.error ? (
        <ProblemMessage error={members.error} action="Could not load the members" />
      ) : !members.data ? (
        <p role="status">Loading the members…</p>
      ) : members.data.length === 0 ? (
        <p className={styles.note}>
          Nobody is assigned to {unit.name}
          {beneath ? ' or the units beneath it' : ''} on {formatDate(on)}.
        </p>
      ) : (
        <ul className={styles.members} aria-label={`Members on ${formatDate(on)}`}>
          {members.data.map((m) => (
            <li key={m.assignment.id}>
              <span className={styles.memberName}>{m.displayName}</span>
              <span className={styles.treeMeta}>{memberLine(m, unit)}</span>
            </li>
          ))}
        </ul>
      )}
    </>
  );
}

/** "Supervisor · Primary · Day shift · from Jan 1, 2026", and the unit beneath when it is not this one. */
export function memberLine(m: UnitMember, unit: OrgUnit): string {
  const a = m.assignment;
  const dates = a.endsOn ? `${formatDate(a.startsOn)} to ${formatDate(a.endsOn)}` : `from ${formatDate(a.startsOn)}`;
  return [
    positionName(a.position),
    kindOfAssignment(a.kind),
    a.shiftName,
    dates,
    a.unitId !== unit.id ? `in ${a.unitName}` : undefined,
  ]
    .filter(Boolean)
    .join(' · ');
}
