// The agency's personnel (roadmap 1.3R, PR 2b and PR 7): each active user with their primary unit today, those with none first,
// since under unit scope their unit and division grants reach no unit's records (1.3 D9, R25); whether they are agency personnel (R27),
// with a filter for those nobody has said it of yet; and a unit or a role about to end. Each row opens the person screen. Inactive
// accounts are left out unless asked for. Both filters are search parameters, so the list can be bookmarked. The units come from the
// structure's list (admin.org). It tells the marker and the roles' ends to a reader who also manages users (admin.users); another
// reader takes them from the access review (audit.read), or is shown neither: what a reader isn't told is never shown as not said.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { CheckboxField } from '../../components/fields';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StandIn } from '../../components/Value';
import { AffiliationValue } from './AffiliationValue';
import {
  personnelQuery,
  reviewPeopleQuery,
  type Affiliation,
  type HeldRole,
  type Personnel,
  type ReviewPerson,
} from './api';
import { endingOn, endsSoon, todayIn } from './dates';
import type { PersonnelSearch } from './personnelSearch';
import styles from './admin.module.css';
import personStyles from './person.module.css';

/** A line of the list, from whichever reads the reader may make. What a reader is not told is undefined, never null. */
export interface PersonnelRow {
  userId: string;
  displayName: string;
  isActive: boolean;
  /** The primary unit today, null for none. */
  unit?: string | null;
  affiliation?: Affiliation;
  /** False for a jurisdiction administrator, whom nobody in the agency marks. */
  hasHomeAgency?: boolean;
  /** The nearest last day of a unit assignment, and of a role. */
  unitEndsOn?: string | null;
  roleEndsOn?: string | null;
  /** The roles held today or from a later day, to whoever reviews access. */
  heldRoles?: HeldRole[];
}

/** The rows, from the structure's list, the access review's, or both. `toldRoles`: the structure's list tells the marker and the roles' ends. */
export function personnelRows(
  personnel: readonly Personnel[] | undefined,
  review: readonly ReviewPerson[] | undefined,
  toldRoles: boolean,
): PersonnelRow[] {
  const reviewed = (p: ReviewPerson) => ({
    affiliation: p.affiliation,
    hasHomeAgency: p.hasHomeAgency,
    roleEndsOn: nearest(p.heldRoles.map((r) => r.endsOn)),
    heldRoles: p.heldRoles,
  });
  if (!personnel)
    return (review ?? []).map((p) => ({
      userId: p.userId,
      displayName: p.displayName,
      isActive: p.isActive,
      ...reviewed(p),
    }));
  const byId = new Map((review ?? []).map((p) => [p.userId, p]));
  return personnel.map((p) => {
    const inReview = byId.get(p.userId);
    return {
      userId: p.userId,
      displayName: p.displayName,
      isActive: p.isActive,
      unit: p.primaryUnitName,
      unitEndsOn: p.unitEndsOn ?? null,
      ...(toldRoles
        ? {
            affiliation: p.affiliation ?? null,
            hasHomeAgency: p.hasHomeAgency ?? true,
            roleEndsOn: p.roleEndsOn ?? null,
          }
        : inReview && reviewed(inReview)),
    };
  });
}

const nearest = (days: readonly (string | null)[]) =>
  days.reduce((first, day) => (day !== null && (first === null || day < first) ? day : first), null);

/** Nobody has said whether they are agency personnel, and somebody in the agency could. */
export const isUnsaid = (p: PersonnelRow) => p.affiliation === null && p.hasHomeAgency !== false;

/**
 * The people to list: active ones (and inactive ones when asked), those with no primary unit today first, then by name,
 * then by id, so two people of one name always come in the same order (the server promises no order).
 */
export function personnelInOrder(people: readonly PersonnelRow[], includeInactive: boolean): PersonnelRow[] {
  return people
    .filter((p) => includeInactive || p.isActive)
    .sort(
      (a, b) =>
        Number(a.unit !== null) - Number(b.unit !== null) ||
        a.displayName.localeCompare(b.displayName, 'en', { sensitivity: 'base' }) ||
        a.userId.localeCompare(b.userId),
    );
}

const count = (n: number, one: string, many: string) => `${n.toLocaleString('en-US')} ${n === 1 ? one : many}`;

export function PersonnelScreen({ includeInactive, onlyUnsaid }: { includeInactive: boolean; onlyUnsaid: boolean }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const canOrg = hasPermission(user, Permissions.adminOrg);
  const canAudit = hasPermission(user, Permissions.auditRead);
  const toldRoles = canOrg && hasPermission(user, Permissions.adminUsers);
  const readsReview = canAudit && !toldRoles;
  const tellsMarker = toldRoles || readsReview;
  const personnel = useQuery({ ...personnelQuery, enabled: canOrg });
  const review = useQuery({ ...reviewPeopleQuery, enabled: readsReview });
  const settings = useAgencySettings();
  const error = personnel.error ?? review.error;
  // The settings say only which day it is in the agency and what ends soon. A role of the agency's own may not read them
  // (config.read): whoever holds it still gets the people and the way to each, without what needs the day.
  // Not `error`, which a later read of a query with no data clears: the rows would leave the table while it runs.
  const withoutDay = !settings.data && settings.isFetched;
  const isLoading = (canOrg && !personnel.data) || (readsReview && !review.data) || (!settings.data && !withoutDay);

  useEffect(() => {
    document.title = 'Personnel — Authority Records';
  }, []);

  const everybody = isLoading
    ? []
    : personnelInOrder(personnelRows(personnel.data, review.data, toldRoles), includeInactive);
  // The filter in an address opened by a reader who isn't told the marker would show an empty list: it is passed over.
  const people = onlyUnsaid && tellsMarker ? everybody.filter(isUnsaid) : everybody;
  const unsaid = everybody.filter(isUnsaid).length;
  const withoutUnit = everybody.filter((p) => p.isActive && p.unit === null).length;
  const today = settings.data ? todayIn(settings.data.timeZoneId) : '';
  const endings = (p: PersonnelRow) =>
    [
      { what: 'A unit assignment', endsOn: p.unitEndsOn },
      { what: 'A role', endsOn: p.roleEndsOn },
    ].flatMap(({ what, endsOn }) =>
      endsSoon(endsOn, today, settings.data?.assignmentEndingNoticeDays ?? 0)
        ? [`${what} ${endingOn(endsOn, today)}`]
        : [],
    );
  const anyEnding = people.some((p) => endings(p).length > 0);

  const columns: DataColumn<PersonnelRow>[] = [
    { id: 'name', header: 'Name', isRowHeader: true, phone: 'title', cell: (p) => p.displayName },
    ...only(canOrg, {
      id: 'unit',
      header: 'Primary unit today',
      phoneLabel: 'Primary unit',
      cell: (p) => p.unit ?? <StandIn className={styles.missing}>No primary unit</StandIn>,
    }),
    ...only(readsReview && !withoutDay, {
      id: 'roles',
      header: 'Roles today',
      width: 12,
      wraps: true,
      cell: (p) => {
        // In the personnel list and not in the review: not told, which is not the same as holding none.
        if (!p.heldRoles) return <StandIn>Not shown to you</StandIn>;
        const held = [...new Set(p.heldRoles.filter((r) => (r.startsOn ?? today) <= today).map((r) => r.displayName))];
        return held.join(', ') || <StandIn>No role</StandIn>;
      },
    }),
    ...only(tellsMarker, {
      id: 'affiliation',
      header: 'Agency personnel',
      width: 11,
      cell: (p) => <AffiliationValue affiliation={p.affiliation} hasHomeAgency={p.hasHomeAgency !== false} />,
    }),
    // Only while somebody listed has one: an empty column tells nobody anything.
    ...only(anyEnding, {
      id: 'ending',
      header: 'Ends soon',
      width: 16,
      wraps: true,
      cell: (p) =>
        endings(p).map((line) => (
          <span key={line} className={personStyles.ending}>
            {line}
          </span>
        )),
    }),
    ...only(includeInactive, {
      id: 'account',
      header: 'Account',
      phone: 'badge',
      cell: (p) => (p.isActive ? 'Active' : 'Inactive'),
    }),
  ];
  const show = (search: PersonnelSearch) =>
    void navigate({
      to: '/admin/personnel',
      search: { ...(search.inactive && { inactive: true }), ...(search.unsaid && { unsaid: true }) },
      replace: true,
    });

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Personnel"
        meta={
          isLoading
            ? 'The agency’s people'
            : [
                count(people.length, 'person', 'people'),
                canOrg &&
                  !onlyUnsaid &&
                  `${count(withoutUnit, 'active person has', 'active people have')} no primary unit today`,
              ]
                .filter(Boolean)
                .join('; ')
        }
      />
      {canOrg && (
        <p className={styles.note}>
          People with no primary unit come first: once access follows units, their unit and division permissions reach
          no unit's records.
        </p>
      )}
      {!canOrg && !canAudit ? (
        <p className={styles.note}>Your role cannot open the agency's personnel.</p>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the personnel" />
      ) : (
        <>
          <div className={personStyles.filters}>
            <CheckboxField
              label="Include inactive accounts"
              isSelected={includeInactive}
              onChange={(on) => show({ inactive: on, unsaid: onlyUnsaid })}
            />
            {tellsMarker && (
              <CheckboxField
                label={`Only people not yet said to be agency personnel or not${isLoading ? '' : ` (${unsaid.toLocaleString('en-US')})`}`}
                isSelected={onlyUnsaid}
                onChange={(on) => show({ inactive: includeInactive, unsaid: on })}
              />
            )}
          </div>
          {withoutDay && (
            <p className={styles.note}>
              The agency’s settings could not be read, so {readsReview && 'the roles held today and '}what ends soon{' '}
              {readsReview ? 'are' : 'is'} not shown.{readsReview && ' Open a person to see their roles.'}
            </p>
          )}
          <DataTable
            label="Personnel"
            columns={columns}
            rows={people}
            rowKey={(p) => p.userId}
            rowHref={(p) => `/app/admin/personnel/${p.userId}`}
            isLoading={isLoading}
            empty={onlyUnsaid && tellsMarker ? 'It has been said of everybody listed.' : 'The agency has no users.'}
          />
        </>
      )}
    </>
  );
}

/** A column a reader is shown only sometimes. */
const only = (shown: boolean, column: DataColumn<PersonnelRow>) => (shown ? [column] : []);
