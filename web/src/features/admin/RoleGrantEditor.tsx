// What a role grants (roadmap 1.3R PR 6, R6 and R8): every permission an agency's roles may hold, by module, each with its scope
// where it has more than one, and marked where it differs from the default or from what is saved. It decides nothing: the
// preview beside it says what the grants do, and the server refuses what the editor may not give.
import { useState } from 'react';
import { AlertTriangle } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField } from '../../components/fields';
import type { AgencyRole, PermissionEntry } from './api';
import {
  byModule,
  canHold,
  edited,
  grantsOf,
  hasDefault,
  missingNeeds,
  scopeName,
  scopeWhenGiven,
  withChange,
  type GrantChanges,
  type PermissionGroup,
} from './roleEditor';
import { listOf } from './ModulesScreen';
import { describe } from './roleWords';
import styles from './roles.module.css';

export interface RoleGrantEditorProps {
  /** The role the changes are made to, as it was when they began. */
  role: AgencyRole;
  catalog: readonly PermissionEntry[];
  changes: GrantChanges;
  /** What people read for a role, by its key. */
  roleName: (key: string) => string;
  isDisabled: boolean;
  onChange: (changes: GrantChanges) => void;
}

export function RoleGrantEditor({ role, catalog, changes, roleName, isDisabled, onChange }: RoleGrantEditorProps) {
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const saved = grantsOf(role.grants);
  const now = edited(saved, changes);
  const groups = byModule(catalog);
  const allOpen = groups.every((g) => open.has(g.module));

  const summary = (group: PermissionGroup) => {
    const given = group.entries.filter((e) => now[e.permission] !== undefined).length;
    const unsaved = group.entries.filter((e) => changes[e.permission] !== undefined).length;
    return `${given} of ${group.entries.length}${unsaved ? `, ${unsaved} not saved` : ''}`;
  };

  return (
    <>
      <div className={styles.panelHead}>
        <h2 id="role-grants" tabIndex={-1}>
          Permissions
        </h2>
        <Button onPress={() => setOpen(allOpen ? new Set() : new Set(groups.map((g) => g.module)))}>
          {allOpen ? 'Close all' : 'Open all'}
        </Button>
      </div>
      <div>
        {groups.map((group) => (
          <details
            key={group.module}
            className={styles.module}
            open={open.has(group.module)}
            onToggle={(e) => {
              const isOpen = e.currentTarget.open;
              if (isOpen === open.has(group.module)) return;
              const next = new Set(open);
              if (isOpen) next.add(group.module);
              else next.delete(group.module);
              setOpen(next);
            }}
          >
            <summary>
              {group.name}
              <span className={styles.count}>{summary(group)}</span>
            </summary>
            {open.has(group.module) && (
              <div className={styles.permissions} role="group" aria-label={group.name}>
                {group.entries.map((entry) => (
                  <PermissionRow
                    key={entry.permission}
                    entry={entry}
                    role={role}
                    catalog={catalog}
                    saved={saved[entry.permission]}
                    scope={now[entry.permission]}
                    heldOnlyBy={canHold(entry, role.name) ? undefined : roleName(entry.heldOnlyBy ?? '')}
                    lacks={now[entry.permission] === undefined ? [] : missingNeeds(entry, now)}
                    isDisabled={isDisabled}
                    onChange={(scope) => onChange(withChange(saved, changes, entry.permission, scope))}
                  />
                ))}
              </div>
            )}
          </details>
        ))}
      </div>
    </>
  );
}

function PermissionRow({
  entry,
  role,
  catalog,
  saved,
  scope,
  heldOnlyBy,
  lacks,
  isDisabled,
  onChange,
}: {
  entry: PermissionEntry;
  role: AgencyRole;
  catalog: readonly PermissionEntry[];
  /** The scope saved, and the one now chosen; undefined where the role does not hold it. */
  saved: string | undefined;
  scope: string | undefined;
  /** The one role that can hold it, where that is another. */
  heldOnlyBy: string | undefined;
  lacks: readonly string[];
  isDisabled: boolean;
  onChange: (scope: string | null) => void;
}) {
  const locked = role.lockedPermissions.includes(entry.permission);
  const byDefault = grantsOf(role.defaultGrants)[entry.permission];
  const changed = saved !== scope;
  const marks = [
    locked && 'Always kept',
    heldOnlyBy !== undefined && `Only ${heldOnlyBy} can hold it`,
    entry.restrictedAccess && 'Restricted access',
    changed && 'Not saved',
    hasDefault(role) && scope !== undefined && byDefault === undefined && 'Not in the default',
    hasDefault(role) && scope === undefined && byDefault !== undefined && 'In the default, not given here',
    scope !== undefined &&
      byDefault !== undefined &&
      byDefault !== scope &&
      `Default: ${scopeName(byDefault).toLowerCase()}`,
  ].filter((mark): mark is string => typeof mark === 'string');
  // A scope the catalogue no longer lists for it is shown as it is held, until another is chosen.
  const scopes = scope === undefined || entry.scopes.includes(scope) ? entry.scopes : [scope, ...entry.scopes];

  return (
    <div className={changed ? `${styles.permission} ${styles.changed}` : styles.permission}>
      <CheckboxField
        label={
          <>
            {entry.description} <code className={styles.code}>{entry.permission}</code>
          </>
        }
        isSelected={scope !== undefined}
        isDisabled={isDisabled || locked || (heldOnlyBy !== undefined && scope === undefined)}
        onChange={(give) => onChange(give ? scopeWhenGiven(role, entry.permission) : null)}
      />
      {marks.length > 0 && (
        <p className={styles.marks}>
          {marks.map((mark) => (
            <span
              key={mark}
              className={
                mark === 'Restricted access'
                  ? `${styles.badge} ${styles.badgeWarning}`
                  : mark === 'Not saved'
                    ? styles.badge
                    : `${styles.badge} ${styles.badgeNeutral}`
              }
            >
              {mark}
            </span>
          ))}
        </p>
      )}
      {lacks.length > 0 && (
        <p className={`${styles.caution} ${styles.indented}`}>
          <AlertTriangle aria-hidden="true" />
          <span>Works only with {listOf(lacks.map((p) => `“${describe(catalog, p)}”`))}, which this role does not have.</span>
        </p>
      )}
      {scope !== undefined && scopes.length > 1 && !locked && (
        <SelectField
          className={styles.scope}
          label={`Reach of ${entry.permission}`}
          options={scopes.map((s) => ({ id: s, label: scopeName(s) }))}
          selectedKey={scope}
          isDisabled={isDisabled}
          onSelectionChange={(s) => {
            if (s !== scope) onChange(s);
          }}
        />
      )}
    </div>
  );
}
