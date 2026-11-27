// The report and its supplements on the case page, as an owner of the shared narratives card
// (components/NarrativesSection.tsx). The case's primary investigator or a supervisor, working cases, writes a
// supplement there without taking the incident's lock, while the case is not closed and the report is Open or Closed
// (an archived or void report takes none). They edit only their own narratives, and on a closed report only their own
// supplements; nobody deletes there (IncidentNarrativeGuard and IncidentNarrativeRules, CaseDetails.razor). The server
// decides each; the card shows its refusal as it words it.
import type { NarrativeOwner } from '../../components/NarrativesSection';
import { api, unwrap } from '../../api/client';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { CaseDetail } from './api';
import { incidentNarrativesQuery } from './api';
import { caseSteps } from './caseActions';

/** Whether a supplement may be written now: who logs work on the case, on a report still open or closed. */
export function maySupplement(user: CurrentUser, detail: CaseDetail, reportStatus: string | undefined): boolean {
  return (
    hasPermission(user, Permissions.recordsWrite) &&
    caseSteps(user, detail).includes('logActivity') &&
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
    add: async (title, content) => {
      await unwrap(() =>
        api.POST('/api/v1/incidents/{id}/narratives', {
          params: { path: { id: incidentId } },
          body: { title, content, asSupplement: true },
        }),
      );
      // A supplement is activity on the case: its clock, the queues, and what the prosecutor has not received.
      await onChanged();
    },
    mayWrite: hasPermission(user, Permissions.recordsWrite) && hasPermission(user, Permissions.caseWork),
    mayDelete: false,
    isEditing: maySupplement(user, detail, reportStatus),
    onActivity: () => undefined,
    noun: 'report',
    canEditItem: (n) =>
      n.createdBy === user.userId &&
      (reportStatus === 'Draft' || reportStatus === 'Open' || (reportStatus === 'Closed' && n.isSupplement)),
    addLabel: 'Write supplement',
    defaultTitle: 'Follow-up supplement',
    // The case page has no Modify: supplements are written here directly, so the empty list never says to press it.
    offersModify: false,
  };
}
