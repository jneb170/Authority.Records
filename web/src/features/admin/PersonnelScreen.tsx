// The agency's personnel (roadmap 1.3R, PR 2b): each active user with their primary unit today, those with none first,
// since under unit scope their unit and division grants reach no unit's records (1.3 D9, R25). Each row opens the person
// screen. Inactive accounts are left out unless asked for (a search parameter, so the list can be bookmarked). For holders
// of admin.org; the route already answers "Page not found" to anyone else. The list shows no e-mail address and no role:
// managing the structure does not need them (PersonnelDto), and role assignments arrive with 1.3R PR 7.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { CheckboxField } from '../../components/fields';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { personnelQuery, type Personnel } from './api';
import styles from './admin.module.css';

/**
 * The people to list: active ones (and inactive ones when asked), those with no primary unit today first, then by name,
 * then by id, so two people of one name always come in the same order (the server promises no order).
 */
export function personnelInOrder(people: readonly Personnel[], includeInactive: boolean): Personnel[] {
  return people
    .filter((p) => includeInactive || p.isActive)
    .sort(
      (a, b) =>
        Number(Boolean(a.primaryUnitId)) - Number(Boolean(b.primaryUnitId)) ||
        a.displayName.localeCompare(b.displayName, 'en', { sensitivity: 'base' }) ||
        a.userId.localeCompare(b.userId),
    );
}

const count = (n: number, one: string, many: string) => `${n.toLocaleString('en-US')} ${n === 1 ? one : many}`;

export function PersonnelScreen({ includeInactive }: { includeInactive: boolean }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const canManage = hasPermission(user, Permissions.adminOrg);
  const { data, error } = useQuery({ ...personnelQuery, enabled: canManage });

  useEffect(() => {
    document.title = 'Personnel — Authority Records';
  }, []);

  const people = data ? personnelInOrder(data, includeInactive) : [];
  const withoutUnit = people.filter((p) => p.isActive && !p.primaryUnitId).length;

  const columns: DataColumn<Personnel>[] = [
    { id: 'name', header: 'Name', isRowHeader: true, phone: 'title', cell: (p) => p.displayName },
    {
      id: 'unit',
      header: 'Primary unit today',
      phoneLabel: 'Primary unit',
      cell: (p) => p.primaryUnitName ?? <span className={styles.missing}>No primary unit</span>,
    },
    ...(includeInactive
      ? [
          {
            id: 'account',
            header: 'Account',
            phone: 'badge',
            cell: (p) => (p.isActive ? 'Active' : 'Inactive'),
          } as DataColumn<Personnel>,
        ]
      : []),
  ];

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Personnel"
        meta={
          data
            ? `${count(people.length, 'person', 'people')}; ${count(withoutUnit, 'active person has', 'active people have')} no primary unit today`
            : "Each person's primary unit today, in the agency's time zone"
        }
      />
      <p className={styles.note}>
        People with no primary unit today come first: once access follows units, their permissions at unit or division
        scope reach no unit's records. Open a person to assign them to a unit, or to end or cancel an assignment.
      </p>
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage the agency's personnel.</p>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the personnel" />
      ) : (
        <>
          <div className={styles.inlineForm}>
            <CheckboxField
              label="Include inactive accounts"
              isSelected={includeInactive}
              onChange={(on) =>
                void navigate({ to: '/admin/personnel', search: on ? { inactive: true } : {}, replace: true })
              }
            />
          </div>
          <DataTable
            label="Personnel"
            columns={columns}
            rows={people}
            rowKey={(p) => p.userId}
            rowHref={(p) => `/app/admin/personnel/${p.userId}`}
            isLoading={!data}
            empty="The agency has no users."
          />
        </>
      )}
    </>
  );
}
