// What a change takes from a role that the editor could not give it again (roadmap 1.3R PR 6, R19): each permission, and who in
// the agency could. Shown inside the question a save or a reset asks, never as a refusal: taking a permission away is always
// allowed (D37). Who holds a permission is read only here, since the read is written to the audit log.
import { useQueries, useQuery } from '@tanstack/react-query';
import { Permissions } from '../../auth/permissions';
import { useCurrentUser } from '../../auth/session';
import { permissionHoldersQuery, type AgencyRole, type PermissionEntry } from './api';
import { listOf } from './ModulesScreen';
import { covers, grantsOf, isCustom, scopeName, whoCanGiveBack, type Grants, type Lost, type Restorers } from './roleEditor';
import { describe } from './roleWords';
import styles from './roles.module.css';

/** For how many permissions the holders are read; past them the rest are listed without. */
export const maxLookedUp = 10;
/** How many people are named for one permission. */
const maxNamed = 3;

export function CannotGiveBack({
  role,
  lost,
  after,
  catalog,
}: {
  role: AgencyRole;
  lost: readonly Lost[];
  /** The role's grants once the change is saved. */
  after: Grants;
  catalog: readonly PermissionEntry[];
}) {
  const me = useCurrentUser().userId;
  const lookedUp = lost.slice(0, maxLookedUp);
  const editors = useQuery(permissionHoldersQuery(Permissions.adminRoles));
  const holders = useQueries({ queries: lookedUp.map((l) => permissionHoldersQuery(l.permission)) });
  const byDefault = isCustom(role) ? {} : grantsOf(role.defaultGrants);

  const who = (l: Lost, index: number) => {
    const read = holders[index];
    if (!read) return 'Who else could was not looked up.';
    if (read.error || editors.error) return 'Who else could was not found out: the lookup failed.';
    if (!read.data || !editors.data) return 'Looking up who else could…';
    const standard = byDefault[l.permission];
    return restorers(
      whoCanGiveBack(l, read.data, editors.data, role.name, after, me),
      standard !== undefined && covers(standard, l.scope),
    );
  };

  return (
    <>
      <p>
        {lost.length === 1
          ? 'You could not give this permission back to the role:'
          : 'You could not give these permissions back to the role:'}
      </p>
      <ul className={styles.bullets}>
        {lost.map((l, index) => (
          <li key={l.permission}>
            {describe(catalog, l.permission)}
            {l.scope !== 'agency' && ` (${scopeName(l.scope).toLowerCase()})`}
            <span className={styles.reach}>
              {why(l)} {who(l, index)}
            </span>
          </li>
        ))}
      </ul>
    </>
  );
}

/** Why the editor could not: nobody gives what they do not hold, nor wider than they hold it (D37). */
function why({ throughThisRole, youHold }: Lost): string {
  if (throughThisRole)
    return youHold === null
      ? 'You hold it for good only through this role, so this takes it from you too.'
      : `You hold it this widely for good only through this role. After this you hold it for ${scopeName(youHold).toLowerCase()} only.`;
  return youHold === null ? 'You do not hold it yourself, or only until a date.' : `You hold it for ${scopeName(youHold).toLowerCase()} only.`;
}

function restorers({ names, complete }: Restorers, standard: boolean): string {
  if (names.length > maxNamed)
    return `${names.slice(0, maxNamed).join(', ')} and ${names.length - maxNamed} more could give it back.`;
  if (names.length > 0) return `${listOf(names)} could give it back.`;
  if (!complete) return 'Nobody was found who could among the people looked through; there may be others.';
  return standard
    ? 'Nobody else in the agency could. A Super user can reset the role to the default, which has it.'
    : 'Nobody else in the agency could.';
}
