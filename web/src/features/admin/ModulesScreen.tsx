// The agency's modules (roadmap 1.3R, PR 2b; 1.3 "Modules switched off" and its unit limits): which functional areas the
// agency uses. A module switched off takes its permissions from everyone in the agency (its screens answer "Page not
// found", its records leave every list) and deletes nothing; one that needs another (cases needs incidents) is off while
// that one is. A module limited to units is used only by members of those units and the units beneath them, as far as
// their roles allow; limited to no unit, it is hidden from everyone. Core modules are always on and cannot be limited.
// For holders of admin.roles (R23); the route already answers "Page not found" to anyone else. Each change sends the
// version the list returned (`expectedVersion`), and the session is read again after it, so the menu follows. One that opens
// restricted access, or a limited module to more people, is asked about first (ConfirmRestrictedAccessDialog, R10). The server
// is the authority on every rule and words every refusal.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Power, PowerOff, Users } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, sessionQuery, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { FormDialog } from '../../components/FormDialog';
import { CheckboxField, SelectField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { notConfirmed, useConfirmedChange } from './ConfirmRestrictedAccessDialog';
import { adminKeys, modulesQuery, setModule, setModuleUnits, unitsQuery, type AgencyModule, type OrgUnit } from './api';
import { unitPath } from './unitTree';
import styles from './admin.module.css';
import { Dd } from '../../components/Value';

/** SetAgencyModuleUnitsValidator: at most this many units in one limit. */
export const maxLimitUnits = 100;

const nameOf = (modules: readonly AgencyModule[], key: string) => modules.find((m) => m.key === key)?.name ?? key;

/** "Incidents", "Incidents and Arrests", "Incidents, Arrests and Cases". */
export function listOf(names: readonly string[]): string {
  if (names.length <= 1) return names[0] ?? '';
  return `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}`;
}

/**
 * The modules this one needs, directly or through another, as the server follows them (ModuleCatalog.DependenciesOf):
 * a module is on only while they are, and a limit on any of them limits it too (AgencyModules.Allows).
 */
export function dependenciesOf(modules: readonly AgencyModule[], key: string): AgencyModule[] {
  const found: AgencyModule[] = [];
  const pending = [...(modules.find((m) => m.key === key)?.dependsOn ?? [])];
  while (pending.length) {
    const wanted = pending.shift();
    const next = modules.find((m) => m.key === wanted);
    if (!next || next.key === key || found.includes(next)) continue;
    found.push(next);
    pending.push(...next.dependsOn);
  }
  return found;
}

/** The modules that need this one, directly or through another: they stop while it is off, and share its limit. */
export function dependantsOf(modules: readonly AgencyModule[], key: string): AgencyModule[] {
  return modules.filter((m) => m.key !== key && dependenciesOf(modules, m.key).some((d) => d.key === key));
}

/** Where the module stands, in words: always on, on, off, or switched on but off for a module it needs. */
export function moduleState(m: AgencyModule, modules: readonly AgencyModule[]): string {
  if (!m.switchable) return 'Always on';
  if (!m.isSwitchedOn) return 'Off';
  if (m.isEnabled) return 'On';
  const off = dependenciesOf(modules, m.key)
    .filter((d) => !d.isEnabled)
    .map((d) => d.name);
  return off.length
    ? `Switched on, but off while ${listOf(off)} ${off.length === 1 ? 'is' : 'are'} off`
    : 'Switched on, but off';
}

/**
 * A limit in words: the members of some units, or nobody. Until the units are read (or when they cannot be), it is told
 * by its count, never by a name it does not have.
 */
export function limitLine(limit: readonly string[], units: readonly OrgUnit[] | undefined): string {
  if (limit.length === 0) return 'Hidden from everyone (limited to no unit)';
  const beneath = `and of the units beneath ${limit.length === 1 ? 'it' : 'them'}`;
  if (!units) return `Only members of ${limit.length === 1 ? 'one unit' : `${limit.length} units`}, ${beneath}`;
  const named = limit.map((id) => (units.some((u) => u.id === id) ? unitPath(units, id) : 'a unit not listed'));
  return `Only members of ${listOf(named)}, ${beneath}`;
}

const lowerFirst = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);

/**
 * Who uses the module: its own limit, or none, and then the limit of each module it needs, which applies to it too (a
 * user must be in a listed unit of every one). Never "everyone" while a module it needs is limited.
 */
export function accessLines(
  m: AgencyModule,
  modules: readonly AgencyModule[],
  units: readonly OrgUnit[] | undefined,
): string[] {
  const inherited = dependenciesOf(modules, m.key).filter((d) => d.limitedToUnitIds != null);
  const own = m.limitedToUnitIds;
  return [
    own != null ? limitLine(own, units) : inherited.length ? 'No limit of its own' : 'Everyone its roles allow',
    // "And": a user must be in a listed unit of every limit, not of any one.
    ...inherited.map((d) => `And, as it needs ${d.name}: ${lowerFirst(limitLine(d.limitedToUnitIds ?? [], units))}`),
  ];
}

/** Switchable modules first, then the core ones; each by name, so the order never depends on the server's. */
export function modulesInOrder(modules: readonly AgencyModule[]): AgencyModule[] {
  return [...modules].sort(
    (a, b) =>
      Number(b.switchable) - Number(a.switchable) ||
      a.name.localeCompare(b.name, 'en', { sensitivity: 'base' }) ||
      a.key.localeCompare(b.key),
  );
}

export function ModulesScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminRoles);
  const { data, error } = useQuery({ ...modulesQuery, enabled: canManage });
  // Unit names for the limits (config.read, which every role holds); the limits show "a unit not listed" without them.
  const units = useQuery({ ...unitsQuery, enabled: canManage });
  const [switchingOff, setSwitchingOff] = useState<AgencyModule>();
  const [limiting, setLimiting] = useState<AgencyModule>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const [busy, setBusy] = useState<string>();
  const confirmed = useConfirmedChange();

  useEffect(() => {
    document.title = 'Modules — Authority Records';
  }, []);

  // The modules, and the session: a module switched off or limited changes the permissions /auth/me lists, the
  // administrator's own included, and the menu follows them.
  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: adminKeys.modules }),
      queryClient.invalidateQueries({ queryKey: sessionQuery.queryKey }),
    ]);

  const toggle = async (m: AgencyModule, enabled: boolean) => {
    if (busy) return;
    // What the change does beyond the module itself, from the list it was made on: a module it needs that is off keeps
    // it off; the modules that need it stop with it.
    const offNeeds = enabled && data ? dependenciesOf(data, m.key).filter((d) => !d.isEnabled) : [];
    const stopping = !enabled && data ? dependantsOf(data, m.key).filter((d) => d.isEnabled) : [];
    setSwitchingOff(undefined);
    setBusy(m.key);
    setProblem(undefined);
    setNotice(undefined);
    try {
      const saved = await confirmed.run((confirmRestrictedAccess) =>
        setModule(m.key, { enabled, expectedVersion: m.version, confirmRestrictedAccess }),
      );
      if (saved === notConfirmed) return;
      await refresh();
      const names = (list: AgencyModule[]) => listOf(list.map((d) => d.name));
      setNotice(
        enabled
          ? offNeeds.length
            ? `${m.name} is switched on, but stays off while ${names(offNeeds)} ${offNeeds.length === 1 ? 'is' : 'are'} off.`
            : `${m.name} is switched on.`
          : stopping.length
            ? `${m.name} is switched off, and ${names(stopping)} with it. Nothing is deleted.`
            : `${m.name} is switched off. Nothing is deleted.`,
      );
    } catch (e) {
      setProblem({ error: e, action: enabled ? `Could not switch on ${m.name}` : `Could not switch off ${m.name}` });
      void refresh();
    } finally {
      setBusy(undefined);
    }
  };

  const ordered = data ? modulesInOrder(data) : [];
  const offDependants = switchingOff && data ? dependantsOf(data, switchingOff.key).filter((d) => d.isEnabled) : [];

  return (
    <>
      <PageHeader eyebrow="Administration" title="Modules" meta="The parts of the records system the agency uses" />
      <p className={styles.note}>
        A module switched off takes its permissions from everyone in the agency: its screens and records are hidden, and
        nothing is deleted, so switching it on again brings everything back. A module limited to units is used only by
        members of those units and the units beneath them, as far as their roles allow.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}
      {units.error && (
        <ProblemMessage error={units.error} action="Could not load the units the modules are limited to" />
      )}
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage the agency's modules.</p>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the modules" />
      ) : !data ? (
        <p role="status">Loading the modules…</p>
      ) : (
        <ul className={styles.cards} aria-label="Modules">
          {ordered.map((m) => {
            const dependants = dependantsOf(data, m.key);
            const on = m.switchable && m.isSwitchedOn;
            return (
              <li key={m.key} className={m.isEnabled ? styles.card : `${styles.card} ${styles.past}`}>
                <h2 className={styles.cardTitle}>{m.name}</h2>
                <p className={styles.cardMeta}>
                  <strong>{moduleState(m, data)}</strong>
                </p>
                <p className={styles.cardText}>{m.description}</p>
                <dl className={styles.facts}>
                  {m.dependsOn.length > 0 && (
                    <>
                      <dt>Needs</dt>
                      <Dd>{listOf(m.dependsOn.map((k) => nameOf(data, k)))}</Dd>
                    </>
                  )}
                  {dependants.length > 0 && (
                    <>
                      <dt>Needed by</dt>
                      <Dd>{listOf(dependants.map((d) => d.name))}</Dd>
                    </>
                  )}
                  {m.switchable && (
                    <>
                      <dt>Used by</dt>
                      {accessLines(m, data, units.data).map((line) => (
                        <Dd key={line}>{line}</Dd>
                      ))}
                    </>
                  )}
                </dl>
                {m.switchable ? (
                  <div className={styles.actions}>
                    <Button
                      // One switch at a time: the others wait, rather than ignore a press. The pressed one stays
                      // focusable (pending), so the focus has somewhere to come back to.
                      isPending={busy === m.key}
                      isDisabled={busy !== undefined && busy !== m.key}
                      onPress={() => {
                        setNotice(undefined);
                        setProblem(undefined);
                        if (on) setSwitchingOff(m);
                        else void toggle(m, true);
                      }}
                    >
                      {on ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
                      {on ? 'Switch off' : 'Switch on'} <span className="sr-only">{m.name}</span>
                    </Button>
                    <Button
                      // Not while a switch is under way: the dialog would start from a version about to change.
                      isDisabled={busy !== undefined}
                      onPress={() => {
                        setNotice(undefined);
                        setProblem(undefined);
                        setLimiting(m);
                      }}
                    >
                      <Users aria-hidden="true" />
                      Who uses it <span className="sr-only">({m.name})</span>
                    </Button>
                  </div>
                ) : (
                  <p className={styles.cardMeta}>A core module: it cannot be switched off or limited to units.</p>
                )}
              </li>
            );
          })}
        </ul>
      )}
      <ConfirmDialog
        isOpen={switchingOff !== undefined}
        title={switchingOff ? `Switch off ${switchingOff.name}?` : ''}
        confirmLabel="Switch off"
        cancelLabel="Keep it on"
        onCancel={() => setSwitchingOff(undefined)}
        onConfirm={() => switchingOff && void toggle(switchingOff, false)}
      >
        {switchingOff && (
          <>
            <p>
              Everyone in the agency loses its permissions while it is off: its screens answer "Page not found" and its
              records leave every list and related-record view. Nothing is deleted, and switching it on again brings
              everything back.
            </p>
            {offDependants.length > 0 && (
              <p>
                {listOf(offDependants.map((d) => d.name))} {offDependants.length === 1 ? 'needs' : 'need'} it, and{' '}
                {offDependants.length === 1 ? 'is' : 'are'} off while it is.
              </p>
            )}
          </>
        )}
      </ConfirmDialog>
      {confirmed.dialog}
      {limiting && (
        <ModuleUnitsDialog
          module={limiting}
          latest={data?.find((m) => m.key === limiting.key)}
          modules={data ?? []}
          units={units.data}
          unitsError={units.error}
          onCancel={() => setLimiting(undefined)}
          onStarted={() => setNotice(undefined)}
          onRefused={() => void refresh()}
          onSaved={async (message) => {
            setLimiting(undefined);
            await refresh();
            setNotice(message);
          }}
        />
      )}
    </>
  );
}

const EVERYONE = 'everyone';
const SOME_UNITS = 'units';
const whoOptions = [
  { id: EVERYONE, label: 'Everyone its roles allow' },
  { id: SOME_UNITS, label: 'Only members of the units chosen' },
];

/** The units a limit can name: active ones, and any inactive one already in it (so it can be taken out), in tree order. */
export function limitChoices(units: readonly OrgUnit[], limit: readonly string[]): OrgUnit[] {
  return units.filter((u) => u.isActive || limit.includes(u.id));
}

function ModuleUnitsDialog({
  module: listed,
  latest: current,
  modules,
  units,
  unitsError,
  onCancel,
  onSaved,
  onStarted,
  onRefused,
}: {
  module: AgencyModule;
  /** The module as the list now holds it: read again after a refusal, so a change made meanwhile shows here. */
  latest: AgencyModule | undefined;
  /** Every module: the ones that need this one share its limit, and a limit on one it needs applies to it too. */
  modules: readonly AgencyModule[];
  units: OrgUnit[] | undefined;
  unitsError: unknown;
  onCancel: () => void;
  onSaved: (notice: string) => Promise<void>;
  onStarted: () => void;
  onRefused: () => void;
}) {
  // The version the dialog began from: a save sends it, so a module changed meanwhile is refused, never overwritten.
  const [base, setBase] = useState(listed);
  const latest = current ?? base;
  const stale = latest.version !== base.version;
  const [who, setWho] = useState(base.limitedToUnitIds == null ? EVERYONE : SOME_UNITS);
  const [chosen, setChosen] = useState<string[]>(() => [...(base.limitedToUnitIds ?? [])]);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [error, setError] = useState<string>();
  const confirmed = useConfirmedChange();
  const formRef = useRef<HTMLFormElement>(null);

  const limited = who === SOME_UNITS;
  const choices = units ? limitChoices(units, base.limitedToUnitIds ?? []) : [];
  // The server applies a module's limit to every module that needs it (AgencyModules.Allows), so the dialog names them.
  const sharing = dependantsOf(modules, base.key).map((d) => d.name);
  const sharingText = listOf(sharing);
  const still = dependenciesOf(modules, base.key)
    .filter((d) => d.limitedToUnitIds != null)
    .map((d) => d.name);
  const toggleUnit = (id: string, on: boolean) => setChosen((c) => (on ? [...c, id] : c.filter((x) => x !== id)));

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    if (limited && chosen.length > maxLimitUnits) {
      setError(`Choose ${maxLimitUnits} units or fewer.`);
      return;
    }
    // The server limits a module only to active units (SetAgencyModuleUnitsHandler): say so before sending.
    const inactive = limited && units ? units.filter((u) => !u.isActive && chosen.includes(u.id)) : [];
    if (inactive.length) {
      setError(`Take out ${listOf(inactive.map((u) => u.name))}: a module is limited only to active units.`);
      return;
    }
    setError(undefined);
    setBusy(true);
    setProblem(undefined);
    onStarted();
    try {
      const saved = await confirmed.run((confirmRestrictedAccess) =>
        setModuleUnits(base.key, {
          limited,
          unitIds: limited ? chosen : [],
          expectedVersion: base.version,
          confirmRestrictedAccess,
        }),
      );
      if (saved === notConfirmed) return;
      const withIt = sharing.length ? `, and ${sharingText} with it` : '';
      await onSaved(
        !limited
          ? still.length
            ? `${base.name} has no limit of its own; the limit on ${listOf(still)}, which it needs, still applies to it.`
            : `${base.name} is used by everyone its roles allow.`
          : chosen.length === 0
            ? `${base.name} is hidden from everyone${withIt}.`
            : `${base.name} is limited to ${chosen.length === 1 ? 'one unit' : `${chosen.length} units`}${withIt}.`,
      );
    } catch (err) {
      setProblem(err);
      onRefused();
    } finally {
      setBusy(false);
    }
  };
  const showNewest = () => {
    setBase(latest);
    setWho(latest.limitedToUnitIds == null ? EVERYONE : SOME_UNITS);
    setChosen([...(latest.limitedToUnitIds ?? [])]);
    setProblem(undefined);
    setError(undefined);
    // The button goes with the notice: the first control takes the focus, to start again.
    formRef.current?.querySelector<HTMLElement>('button:not([data-info-tip])')?.focus();
  };

  return (
    <FormDialog isOpen title={`Who uses ${base.name}`} onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {sharing.length > 0 && (
          <p className={styles.note}>
            {sharingText} {sharing.length === 1 ? 'needs' : 'need'} {base.name}: a limit here limits{' '}
            {sharing.length === 1 ? 'it' : 'them'} too.
          </p>
        )}
        {still.length > 0 && (
          <p className={styles.note}>
            The limit on {listOf(still)}, which {base.name} needs, applies to it whatever is chosen here.
          </p>
        )}
        <SelectField
          label="Who uses it"
          isRequired
          help="Members of a unit chosen, and of the units beneath it, use the module as far as their roles allow."
          options={whoOptions}
          selectedKey={who}
          onSelectionChange={(key) => {
            setWho(key);
            setError(undefined);
          }}
        />
        {limited &&
          (unitsError ? (
            <ProblemMessage error={unitsError} action="Could not load the units" />
          ) : !units ? (
            <p role="status">Loading the units…</p>
          ) : (
            <fieldset className={styles.unitChoices}>
              <legend>Units</legend>
              {choices.length === 0 ? (
                <p className={styles.note}>The agency has no active unit yet.</p>
              ) : (
                choices.map((u) => (
                  <div
                    key={u.id}
                    className={styles.unitChoice}
                    style={{ paddingInlineStart: `calc(var(--space-4) * ${u.depth})` }}
                  >
                    <CheckboxField
                      label={`${u.name}${u.isActive ? '' : ' (inactive: take it out)'}`}
                      isSelected={chosen.includes(u.id)}
                      onChange={(on) => toggleUnit(u.id, on)}
                    />
                  </div>
                ))
              )}
            </fieldset>
          ))}
        {limited && units && chosen.length === 0 && (
          <StatusMessage
            kind="warning"
            title={`No unit is chosen: saving hides ${base.name} from everyone in the agency${
              sharing.length ? `, and ${sharingText} with it` : ''
            }`}
          >
            <p>Nobody uses it until a unit is chosen or the limit is lifted.</p>
          </StatusMessage>
        )}
        {error && <StatusMessage kind="error" title={error} />}
        {problem !== undefined && <ProblemMessage error={problem} action="Could not change who uses the module" />}
        {stale && (
          <StatusMessage
            kind="warning"
            title="Someone else changed this module meanwhile"
            actions={<Button onPress={showNewest}>Show the newest version</Button>}
          >
            <p>Saving what is on screen is refused. Show the newest version, then make your change again.</p>
          </StatusMessage>
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy} isDisabled={limited && !units}>
            Save
          </Button>
        </div>
      </form>
      {confirmed.dialog}
    </FormDialog>
  );
}
