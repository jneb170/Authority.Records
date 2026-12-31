// What a person may do in the agency today (roadmap 1.3R, PR 7, R11 and R23): every permission their roles hold, by module, with how
// far it reaches and the roles it comes from, what is still to come, and what does not reach them and why. The server works it out by
// the checks every request makes. Read only once somebody asks for it: each read is a row of the audit log.
import { useId, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle } from 'lucide-react';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { personAccessQuery, type EffectiveAccess, type EffectivePermission, type Reader } from './api';
import { heldDays } from './dates';
import { listOf } from './ModulesScreen';
import { scopeName } from './roleEditor';
import { count } from './roleWords';
import styles from './person.module.css';

export function PersonAccess({ userId, name, reader }: { userId: string; name: string; reader: Reader }) {
  const [open, setOpen] = useState(false);
  const access = useQuery({ ...personAccessQuery(userId, reader), enabled: open });
  const headingId = useId();
  const bodyId = useId();
  return (
    <section className={styles.section} aria-labelledby={headingId}>
      <div className={styles.sectionHead}>
        <h2 id={headingId} className={styles.sectionTitle}>
          What they may do today
        </h2>
        <Button aria-expanded={open} aria-controls={bodyId} onPress={() => setOpen(!open)}>
          {open ? 'Hide' : 'Show'} <span className="sr-only">what {name} may do today</span>
        </Button>
      </div>
      {!open && (
        <p className={styles.note}>Every permission, and the role it comes from. The audit log records who looks.</p>
      )}
      <div id={bodyId} className={styles.section} hidden={!open}>
        {isProblem(access.error) && access.error.code === ProblemCodes.notFound ? (
          // The demo's shared account is nobody's to review: the page reads its roles, and this has nothing to say.
          <p className={styles.note}>What this person may do is not shown here.</p>
        ) : access.error ? (
          <ProblemMessage error={access.error} action="Could not work out what they may do" />
        ) : !access.data ? (
          <p role="status">Working it out…</p>
        ) : (
          <AccessBody access={access.data} />
        )}
      </div>
    </section>
  );
}

interface ModuleGroup {
  module: string;
  name: string;
  permissions: EffectivePermission[];
}

/** The permissions by the module they belong to, in the catalogue's order. */
function byModule(permissions: readonly EffectivePermission[]): ModuleGroup[] {
  const groups = new Map<string, ModuleGroup>();
  for (const p of permissions) {
    const group = groups.get(p.module);
    if (group) group.permissions.push(p);
    else groups.set(p.module, { module: p.module, name: p.moduleName, permissions: [p] });
  }
  return [...groups.values()];
}

/** The powers over the whole jurisdiction, which no agency's role gives (Permissions.IsJurisdictionLevel). */
const powers: Record<string, string> = {
  'jurisdiction.agency-setup': 'Set up the jurisdiction’s agencies',
  'jurisdiction.settings': 'Change the jurisdiction’s settings',
  'super.jurisdictions': 'Manage every jurisdiction',
  'super.audit-read': 'Read every agency’s audit log',
  'super.audit-manage': 'Manage the audit log of the whole system',
};

function AccessBody({ access }: { access: EffectiveAccess }) {
  const groups = byModule(access.permissions);
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const allOpen = groups.every((g) => open.has(g.module));
  const toggle = (module: string, isOpen: boolean) => {
    if (isOpen === open.has(module)) return;
    const next = new Set(open);
    if (isOpen) next.add(module);
    else next.delete(module);
    setOpen(next);
  };
  const missing = access.permissions.filter((p) => !p.inEffect).length;
  const units = access.units.map((u) => (u.supervises ? `${u.name} (supervisor)` : u.name));
  return (
    <>
      {!access.isActive && (
        <StatusMessage kind="info" title="This account is inactive">
          Nobody can sign in with it, so nothing below can be used until it is active again.
        </StatusMessage>
      )}
      <p className={styles.note}>
        {access.permissions.length === 0
          ? 'Their roles give them nothing in this agency.'
          : `${count(access.permissions.length - missing, 'permission')} in effect${missing > 0 ? `, ${missing} not` : ''}.`}{' '}
        {units.length > 0 ? `In ${listOf(units)} today.` : 'In no unit today.'}
        {!access.scopesByUnit &&
          ' This agency does not organize access by unit, so a unit’s or a division’s records are the whole agency’s.'}
      </p>
      {access.jurisdictionPowers.length > 0 && (
        <div>
          <h3 className={styles.rowTitle}>Over the whole jurisdiction</h3>
          <ul className={styles.bullets}>
            {access.jurisdictionPowers.map((p) => (
              <li key={p}>{powers[p] ?? p}</li>
            ))}
          </ul>
        </div>
      )}
      {groups.length > 0 && (
        <div>
          <Button onPress={() => setOpen(allOpen ? new Set() : new Set(groups.map((g) => g.module)))}>
            {allOpen ? 'Close all' : 'Open all'}
          </Button>
          <div className={styles.modules}>
            {groups.map((group) => (
              <details
                key={group.module}
                className={styles.module}
                open={open.has(group.module)}
                onToggle={(e) => toggle(group.module, e.currentTarget.open)}
              >
                <summary>
                  {group.name}
                  <span className={styles.count}>{summary(group)}</span>
                </summary>
                {open.has(group.module) && (
                  <ul className={styles.permissions} aria-label={group.name}>
                    {group.permissions.map((p) => (
                      <PermissionLine key={p.permission} permission={p} access={access} />
                    ))}
                  </ul>
                )}
              </details>
            ))}
          </div>
        </div>
      )}
    </>
  );
}

function summary({ permissions }: ModuleGroup): string {
  const missing = permissions.filter((p) => !p.inEffect).length;
  return `${permissions.length - missing} in effect${missing > 0 ? `, ${missing} not` : ''}`;
}

const source = (r: EffectivePermission['fromRoles'][number]) =>
  r.startsOn === null ? r.displayName : `${r.displayName} (${heldDays(r).replace(/^From/, 'from')})`;

function PermissionLine({ permission: p, access }: { permission: EffectivePermission; access: EffectiveAccess }) {
  const scope = p.effectiveScope ?? p.scope;
  const through = p.throughUnits.map((id) => access.units.find((u) => u.unitId === id)?.name ?? 'one of their units');
  return (
    <li>
      <span className={styles.value}>{p.description}</span>
      {!p.inEffect && (
        <span className={styles.caution}>
          <AlertTriangle aria-hidden="true" />
          {/* What is only to come says how far and from when below, in the lines of the roles that bring it. */}
          <span>{p.notInEffect === 'not-started' ? 'Not yet in effect.' : `Not in effect. ${p.note ?? ''}`}</span>
        </span>
      )}
      {p.notInEffect !== 'not-started' && (
        <span className={styles.rowLine}>
          {scopeName(scope)}
          {p.fromRoles.length > 0 && <> · from {listOf(p.fromRoles.map(source))}</>}
          {through.length > 0 && <> · open to {listOf(through)}</>}
        </span>
      )}
      {p.laterRoles.map((r) => (
        <span key={`${r.role} ${r.startsOn}`} className={styles.rowLine}>
          To come: {scopeName(r.scope).toLowerCase()}, from {source(r)}
        </span>
      ))}
    </li>
  );
}
