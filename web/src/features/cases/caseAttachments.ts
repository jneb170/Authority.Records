// The case as an attachment owner (components/AttachmentsSection.tsx, roadmap 1.8). A case has no lock and no Modify
// (A9, A12): its files change when this session may work the case, as AttachmentOwnerRules.CaseAsync decides: a holder of
// case.supervise, or the case's primary investigator holding case.work while it is not closed (a closed case,
// case.supervise only). Adding needs records.write, removing and restoring records.delete. The server also refuses while
// the case's incident is deleted, and checks the scope of each permission; its refusal is shown as it words it.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { AttachmentOwner } from '../../components/AttachmentsSection';
import { caseKeys, type CaseDetail } from './api';
import { caseRoles } from './caseActions';

/** Whether this session may change the case's files now (A9): a supervisor, or its primary investigator on an open case. */
export function mayChangeCaseFiles(user: CurrentUser, detail: CaseDetail): boolean {
  const { isSupervisor, works, isPrimary } = caseRoles(user, detail);
  return isSupervisor || (works && isPrimary && detail.summary.status !== 'Closed');
}

export function caseAttachmentOwner(detail: CaseDetail, user: CurrentUser): AttachmentOwner {
  const may = mayChangeCaseFiles(user, detail);
  return {
    route: 'cases',
    id: detail.summary.id,
    noun: 'case',
    mayAdd: may && hasPermission(user, Permissions.recordsWrite),
    mayRemove: may && hasPermission(user, Permissions.recordsDelete),
    isEditing: may,
    // The case page has no Modify: the empty list never says to press it.
    offersModify: false,
    // What the prosecutor has not received yet, its files among them (roadmap 1.8, D26).
    alsoInvalidates: [caseKeys.filings(detail.summary.id)],
  };
}
