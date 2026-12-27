// The report and its supplements on the case page, as an owner of the shared narratives card
// (components/NarrativesSection.tsx). The case's primary investigator or a supervisor, working cases, writes a
// supplement there without taking the incident's lock, while the case is not closed and the report is Open or Closed
// (an archived or void report takes none). They edit only their own narratives, and on a closed report only their own
// supplements; nobody deletes there (IncidentNarrativeGuard and IncidentNarrativeRules, CaseDetails.razor). The server
// decides each; the card shows its refusal as it words it.
import type { NarrativeOwner } from '../../components/NarrativesSection';
import { narrativeKindValues } from '../../components/NarrativeKind';
import { api, unwrap } from '../../api/client';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { CaseDetail } from './api';
import { caseKeys, incidentNarrativesQuery } from './api';
import { caseRoles } from './caseActions';

/**
 * Who works the case for its supplements (SupplementWriting.WorksTheCaseAsync on the server): a case.supervise holder, or the
 * primary investigator with case.work, while the case is not closed.
 */
function worksTheCase(user: CurrentUser, detail: CaseDetail): boolean {
  const { isSupervisor, works, isPrimary } = caseRoles(user, detail);
  return detail.summary.status !== 'Closed' && (isSupervisor || (works && isPrimary));
}

/** Whether a supplement may be written now: who works the case, with records.write, on a report open or closed. */
export function maySupplement(user: CurrentUser, detail: CaseDetail, reportStatus: string | undefined): boolean {
  return (
    hasPermission(user, Permissions.recordsWrite) &&
    worksTheCase(user, detail) &&
    (reportStatus === 'Open' || reportStatus === 'Closed')
  );
}

export function supplementOwner(
  detail: CaseDetail,
  user: CurrentUser,
  reportStatus: string | undefined,
  onChanged: () => Promise<unknown>,
): NarrativeOwner {
  const incidentId = detail.summary.incidentId;
  return {
    list: incidentNarrativesQuery(incidentId),
    startKind: narrativeKindValues.followUp,
    add: async (title, content, kindId) => {
      await unwrap(() =>
        api.POST('/api/v1/incidents/{id}/narratives', {
          params: { path: { id: incidentId } },
          body: { title, content, asSupplement: true, kindId },
        }),
      );
      // A supplement is activity on the case: its clock, the queues, and what the prosecutor has not received.
      await onChanged();
    },
    mayWrite: hasPermission(user, Permissions.recordsWrite) && worksTheCase(user, detail),
    // An edit changes what the prosecutor has not received (CaseDisclosableItems): the case and its filings are read
    // again ("detail" is their common prefix).
    alsoInvalidates: [caseKeys.detail(detail.summary.id)],
    mayDelete: false,
    isEditing: maySupplement(user, detail, reportStatus),
    onActivity: () => undefined,
    noun: 'report',
    canEditItem: (n) =>
      n.createdBy === user.userId && (reportStatus === 'Open' || (reportStatus === 'Closed' && n.isSupplement)),
    addLabel: 'Write supplement',
    defaultTitle: 'Follow-up supplement',
    // The case page has no Modify: supplements are written here directly, so the empty list never says to press it.
    offersModify: false,
  };
}
