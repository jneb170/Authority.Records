// Who may change what on an incident, decided in one place so every control (Modify, the lifecycle bar, offenses,
// narratives, people, NIBRS) follows the same answer (Documents/specs/web-incidents.md, "Room for report approval").
// It mirrors what the classic IncidentDetails.razor offered (removed in classic retirement B4); the server still
// decides and refuses what it must. Report approval (1.1) extends it with the review state once IncidentDto carries
// one: a structure, not a boolean, so an approved report can say "edit only through an amendment, with a reason".
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { Incident } from './api';

/** Statuses whose report can be modified (as the classic IncidentDetails.razor had it: Draft and Open, not deleted or
 * voided). */
const modifiable = new Set(['Draft', 'Open']);

export interface IncidentEditability {
  /** Whether Modify is offered (the permission and the record's state; another user's lock is the banner's). */
  canModify: boolean;
  /** Whether Modify asks for a reason first (an amendment of an approved report, 1.1 PR 3). */
  modifyNeedsReason: boolean;
  /** Why the report cannot be modified, for the user, when it cannot. */
  reason: string | undefined;
  /** Per section, whether it can change while editing. */
  sections: {
    details: boolean;
    offenses: boolean;
    people: boolean;
    narratives: boolean;
    /**
     * Supplements are never part of Modify: they are written outside it, by those the server admits (the review's
     * `actions.canWriteSupplement`, post-MVP item 3), on an open or closed report.
     */
    supplements: false;
    nibrs: boolean;
    /**
     * Its files (roadmap 1.8, A12): while it can be modified, on an approved report through the amendment Modify opens
     * (A3); unlike its narratives, an approved report takes files in an amendment.
     */
    attachments: boolean;
  };
}

export function incidentEditability(incident: Incident, user: CurrentUser): IncidentEditability {
  const mayWrite = hasPermission(user, Permissions.incidentWrite);
  const state = incident.isDeleted
    ? 'This report is deleted. It is read only until it is restored.'
    : incident.isVoided
      ? 'This report is voided and cannot be changed.'
      : !modifiable.has(incident.status)
        ? `A report in ${incident.status} status cannot be edited.`
        : incident.reviewStatus === 'Pending'
          ? 'This report is waiting for review. Nothing about it can change until a reviewer approves or returns it.'
          : undefined;
  const canModify = mayWrite && state === undefined;
  // An approved report's own narratives are fixed, even in an amendment and once one has sent it back for approval
  // (Amended), 1.1 PR 3: supplements add to it.
  const approved = incident.reviewStatus === 'Approved';
  const narrativesFixed = approved || incident.reviewStatus === 'Amended';
  return {
    canModify,
    // Shown only; the review's `actions.modifyNeedsAmendment` decides whether Modify asks for the reason.
    modifyNeedsReason: canModify && approved,
    reason: state ?? (mayWrite ? undefined : 'You can read this report but not edit it.'),
    sections: {
      details: canModify,
      offenses: canModify,
      people: canModify,
      narratives: canModify && !narrativesFixed,
      supplements: false,
      nibrs: canModify,
      attachments: canModify,
    },
  };
}
