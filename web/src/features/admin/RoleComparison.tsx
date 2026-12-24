// How a role stands to its default (roadmap 1.3R PR 6, R8): what was added, taken away or given another reach, and the reset.
import { RotateCcw } from 'lucide-react';
import { Button } from '../../components/Button';
import type { AgencyRole, PermissionEntry } from './api';
import { differences, grantsOf, hasDefault, isCustom, scopeName, type Difference } from './roleEditor';
import { describe } from './roleWords';
import styles from './roles.module.css';

/** The differences in words, one list for each kind there is. */
export function DifferenceLists({
  catalog,
  changes,
  words,
}: {
  catalog: readonly PermissionEntry[];
  changes: readonly Difference[];
  words: { added: string; removed: string; rescoped: string };
}) {
  const line = (d: Difference) => {
    const text = describe(catalog, d.permission);
    if (d.from !== null && d.to !== null)
      return `${text}: ${scopeName(d.to).toLowerCase()}, not ${scopeName(d.from).toLowerCase()}`;
    // The reach is worth saying only where it is narrower than the usual one.
    const scope = d.to ?? d.from ?? 'agency';
    return scope === 'agency' ? text : `${text} (${scopeName(scope).toLowerCase()})`;
  };
  const lists: [string, Difference[]][] = [
    [words.added, changes.filter((d) => d.from === null)],
    [words.removed, changes.filter((d) => d.to === null)],
    [words.rescoped, changes.filter((d) => d.from !== null && d.to !== null)],
  ];
  return lists
    .filter(([, list]) => list.length > 0)
    .map(([title, list]) => (
      <div key={title}>
        <p>
          <strong>{title}</strong>
        </p>
        <ul className={styles.bullets}>
          {list.map((d) => (
            <li key={d.permission}>{line(d)}</li>
          ))}
        </ul>
      </div>
    ));
}

export function RoleComparison({
  role,
  catalog,
  baseName,
  isBusy,
  onReset,
}: {
  role: AgencyRole;
  catalog: readonly PermissionEntry[];
  /** What people read for the role this one was made from. */
  baseName: string | undefined;
  isBusy: boolean;
  /** Absent where the role cannot be reset (retired). */
  onReset?: () => void;
}) {
  const custom = isCustom(role);
  if (!hasDefault(role)) return null;
  const changes = differences(catalog, grantsOf(role.defaultGrants), grantsOf(role.grants));
  const follows = !custom && !role.isCustomized;
  return (
    <section aria-labelledby="role-default" className={styles.panel}>
      <h2 id="role-default">{custom ? `Compared with the default of ${baseName}` : 'Compared with the default'}</h2>
      {follows ? (
        <p>This role follows the default: what an update adds to the default, it gets.</p>
      ) : (
        <>
          {role.basis === 'Legacy' ? (
            <p>
              This role keeps what it gave before the standard roles were set anew, together with what they give now. Reset it
              to follow the default.
            </p>
          ) : custom ? (
            <p className={styles.note}>
              A role of the agency’s own keeps its own list. It was made from {baseName}, and does not follow it. What the agency
              itself changed in {baseName} counts as a difference here.
            </p>
          ) : (
            <p className={styles.note}>
              This role was changed, so it no longer follows the default. What an update adds to the default is offered here
              first.
            </p>
          )}
          {changes.length === 0 ? (
            <p>It gives what the default gives.</p>
          ) : (
            <DifferenceLists
              catalog={catalog}
              changes={changes}
              words={{ added: 'Added', removed: 'Taken away', rescoped: 'Another reach' }}
            />
          )}
          {onReset && (changes.length > 0 || !custom) && (
            <div className={styles.actions}>
              <Button isDisabled={isBusy} onPress={onReset}>
                <RotateCcw aria-hidden="true" />
                Reset to the default
              </Button>
            </div>
          )}
        </>
      )}
    </section>
  );
}
