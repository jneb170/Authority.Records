// The unit-scope readiness panel (1.3R, R25): what unit and division scope cover now (OrganizationScope), and what a change
// to "the user's units" would do: how many active people have no primary unit today (GetPersonnelQuery), whose grants
// at unit or division scope would then reach no unit's records, only their own, assigned and unowned ones (1.3 D9), and
// which roles hold a grant at unit or division scope (GET /roles, shown only with admin.roles). It links to the setting
// and never changes it: the setting is the Agency Settings page's, and setting it back to the whole agency also needs
// admin.roles (owner, 6 December).
import { useQuery } from '@tanstack/react-query';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ProblemMessage } from '../../components/ProblemMessage';
import { agencySettingsViewQuery, personnelQuery, rolesQuery, type AgencyRoles, type AgencySettingsView, type Personnel } from './api';
import styles from './admin.module.css';

/** ConfigurationKeys.OrganizationScope and its values (OrganizationScopes). */
export const OrganizationScopeKey = 'OrganizationScope';
const Units = 'Units';
const unitScopes = new Set(['unit', 'division']);

/** The setting's value as the agency uses it (the default when unset), and the words for it. */
export function organizationScope(view: AgencySettingsView): { value: string; label: string } | undefined {
  const setting = view.areas.flatMap((a) => a.settings).find((s) => s.key === OrganizationScopeKey);
  if (!setting) return undefined;
  const value = setting.effectiveValue ?? setting.defaultValue ?? 'AgencyWide';
  return { value, label: setting.allowedValues.find((c) => c.code === value)?.label ?? value };
}

/**
 * Active people with no primary assignment today: under unit scope, their unit and division grants reach no unit's records,
 * only their own, those they are assigned to and those with no owning unit.
 */
export function unassigned(people: readonly Personnel[]): Personnel[] {
  return people.filter((p) => p.isActive && !p.primaryUnitId);
}

/** The roles holding any permission at unit or division scope, by the name people read. */
export function rolesWithUnitGrants(roles: AgencyRoles): string[] {
  return roles.roles
    .filter((r) => r.grants.some((g) => unitScopes.has(g.scope.toLowerCase())))
    .map((r) => r.displayName || r.name);
}

const people = (n: number) => (n === 1 ? '1 active person has' : `${n.toLocaleString('en-US')} active people have`);

export function UnitScopeReadiness() {
  const user = useCurrentUser();
  const canReadRoles = hasPermission(user, Permissions.adminRoles);
  const canChange = hasPermission(user, Permissions.adminConfig);
  const settings = useQuery(agencySettingsViewQuery);
  const personnel = useQuery(personnelQuery);
  const roles = useQuery({ ...rolesQuery, enabled: canReadRoles });

  const scope = settings.data ? organizationScope(settings.data) : undefined;
  const followsUnits = scope?.value === Units;
  const waiting = unassigned(personnel.data ?? []);
  const granting = roles.data ? rolesWithUnitGrants(roles.data) : [];

  return (
    <section className={styles.readiness} aria-labelledby="unit-scope-heading">
      <h2 id="unit-scope-heading">Access by unit</h2>
      {settings.error ? (
        <ProblemMessage error={settings.error} action="Could not read what unit and division scope cover" />
      ) : !settings.data ? (
        <p role="status">Loading the agency's settings…</p>
      ) : !scope ? (
        <p className={styles.note}>This agency has no setting for what unit and division scope cover.</p>
      ) : (
        <p>
          Unit and division scope cover: <strong>{scope.label}</strong>.{' '}
          {followsUnits
            ? "A permission held at unit or division scope covers the records owned by the holder's units."
            : "A permission held at unit or division scope covers the whole agency until this changes to the user's units."}
        </p>
      )}
      <ul className={styles.readinessList}>
        <li>
          {personnel.error ? (
            <ProblemMessage error={personnel.error} action="Could not count the people with no unit" />
          ) : !personnel.data ? (
            <span role="status">Counting the people with no unit…</span>
          ) : waiting.length === 0 ? (
            'Every active person has a primary unit today.'
          ) : (
            `${people(waiting.length)} no primary unit today, so the records they write have no owning unit. ${
              followsUnits ? 'Their' : 'Once access follows units, their'
            } permissions at unit or division scope reach no unit's records: only their own, those they are assigned to and those with no owning unit.`
          )}
        </li>
        {canReadRoles && (
          <li>
            {roles.error ? (
              <ProblemMessage error={roles.error} action="Could not read the roles" />
            ) : !roles.data ? (
              <span role="status">Reading the roles…</span>
            ) : granting.length === 0 ? (
              'No role holds a permission at unit or division scope, so the setting narrows nothing yet.'
            ) : (
              `Roles holding a permission at unit or division scope: ${granting.join(', ')}.`
            )}
          </li>
        )}
      </ul>
      <p className={styles.note}>
        {canChange ? (
          <>
            The setting is “What unit and division scope cover” on the{' '}
            <a href="/admin/configurations">Agency Settings page</a> (classic view). Setting it back to the whole agency
            also needs the permission to manage roles.
          </>
        ) : (
          "An administrator who manages the agency's settings changes it on the Agency Settings page."
        )}
      </p>
    </section>
  );
}
