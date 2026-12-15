// The arrest's lifecycle actions (Documents/specs/web-arrests.md, "Lifecycle"): which the record offers, in one tested
// function, and what each says. It mirrors the server's checks so a button is not offered that is sure to be refused;
// it is not a lifecycle the client enforces. Every action still shows the server's refusal as it words it, and the
// record is read again after each. When the API serves the actions it allows, the screen uses that and this goes.
//
// The server's checks (Modules.Records.Application/Arrests/Commands): each needs arrest.write (delete and restore need
// arrest.delete) and refuses while someone else is editing (RecordLockRules.EnsureNotBeingEditedByAnother); Finalize
// needs Open or Closed; Archive needs the arrest final (arrest.archive.not-final); the lifecycle policy decides the
// status moves and Close's agency rules (a 422 in the server's words). Only a draft arrest can be deleted (the owner,
// 2026-11-26): Delete is offered for a Draft only. The server does not refuse a delete in another status yet
// (SoftDeleteArrestHandler checks no status), which the API track has been told (spec, "API gaps").
//
// The actions are offered outside edit mode: a save or a release comes first, so an action never runs over unsaved
// edits, and none of them needs this user's lock.
import { api, unwrap } from '../../api/client';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { Arrest } from './api';

export type ArrestActionId = 'open' | 'finalize' | 'close' | 'archive' | 'delete';

export interface ArrestAction {
  id: ArrestActionId;
  label: string;
  confirmTitle: string;
  /** The classic page's wording: what it does and what follows. */
  confirmBody: string;
  confirmLabel: string;
  destructive: boolean;
  /** Said once it is done. */
  done: string;
}

const catalogue: Record<ArrestActionId, Omit<ArrestAction, 'id'>> = {
  open: {
    label: 'Open',
    confirmTitle: 'Open this arrest?',
    confirmBody: 'Its status changes from Draft to Open.',
    confirmLabel: 'Open the arrest',
    destructive: false,
    done: 'Arrest opened.',
  },
  finalize: {
    label: 'Finalize',
    confirmTitle: 'Mark this arrest final?',
    confirmBody: 'It is marked final. Closing its incidents requires it, and it must be final before it is archived.',
    confirmLabel: 'Finalize',
    destructive: false,
    done: 'Arrest marked final.',
  },
  close: {
    label: 'Close',
    confirmTitle: 'Close this arrest?',
    confirmBody: 'A closed arrest cannot be edited. Once it is final it can be archived.',
    confirmLabel: 'Close the arrest',
    destructive: false,
    done: 'Arrest closed.',
  },
  archive: {
    label: 'Archive',
    confirmTitle: 'Archive this arrest?',
    confirmBody: 'Archiving cannot be undone. An archived arrest is the permanent record.',
    confirmLabel: 'Archive',
    destructive: true,
    done: 'Arrest archived.',
  },
  delete: {
    label: 'Delete',
    confirmTitle: 'Delete this draft arrest?',
    confirmBody: 'It leaves the arrests list. You can undo this from the message that follows.',
    confirmLabel: 'Delete',
    destructive: true,
    done: 'Arrest deleted.',
  },
};

const action = (id: ArrestActionId): ArrestAction => ({ id, ...catalogue[id] });

/**
 * What the arrest report's review (roadmap 1.1 PR 7) says opening, closing and finalizing need, from the review read
 * (`GET /arrests/{id}/review`): the aggregate's own OpenNeedsApproval and CloseNeedsApproval, which the open, close and
 * finalize commands refuse by. Undefined until the review answers: the actions are then offered as before, and a
 * refusal is shown as the server words it.
 */
export interface ArrestReviewGates {
  /** Only an approval opens this draft (the agency reviews arrest reports): Submit, in the review panel, not Open. */
  openNeedsApproval: boolean;
  /** It waits for review, or must be approved first: neither Close nor Finalize yet. */
  closeNeedsApproval: boolean;
  /** A submission is waiting: nothing about the arrest changes, so no Open or Delete either. */
  pending: boolean;
}

/**
 * The actions the record offers this user now. `editing`: this user is editing (the actions wait for Save or Release);
 * `heldByOther`: someone else holds a live lock (the server refuses every action; the lock banner says who); `review`:
 * what the arrest's review needs first, where the agency reviews arrest reports. `typeMissing`: the agency requires an
 * arrest type and the arrest has none, so Finalize on an open arrest and Close are refused until it does
 * (`arrest.finalize.type-required`, `arrest.close.type-required`); the readiness checklist says what to add.
 */
export function arrestActions(
  arrest: Pick<Arrest, 'status' | 'isFinalized'>,
  user: CurrentUser,
  editing: boolean,
  heldByOther: boolean,
  review?: ArrestReviewGates,
  typeMissing = false,
): ArrestAction[] {
  if (editing || heldByOther) return [];
  const may = (p: string) => hasPermission(user, p);
  const list: ArrestAction[] = [];
  const s = arrest.status;
  const held = review?.pending === true;
  const unapproved = review?.closeNeedsApproval === true;
  if (may(Permissions.arrestWrite)) {
    if (s === 'Draft' && !held && !review?.openNeedsApproval) list.push(action('open'));
    // A closed arrest is finalized without the type: it cannot be locked to add one (FinalizeArrestHandler).
    if ((s === 'Open' || s === 'Closed') && !arrest.isFinalized && !(s === 'Open' && (unapproved || typeMissing)))
      list.push(action('finalize'));
    if (s === 'Open' && !unapproved && !typeMissing) list.push(action('close'));
    // Archive asks for a final arrest; a closed one that is not final is offered Finalize first.
    if (s === 'Closed' && arrest.isFinalized) list.push(action('archive'));
  }
  if (s === 'Draft' && !held && may(Permissions.arrestDelete)) list.push(action('delete'));
  return list;
}

/** Sends the action. 200 with the arrest, or 204; refusals throw as problems. */
export async function runArrestAction(id: string, which: ArrestActionId): Promise<void> {
  const path = { params: { path: { id } } };
  switch (which) {
    case 'open':
      await unwrap(() => api.POST('/api/v1/arrests/{id}/open', path));
      return;
    case 'finalize':
      await unwrap(() => api.POST('/api/v1/arrests/{id}/finalize', path));
      return;
    case 'close':
      await unwrap(() => api.POST('/api/v1/arrests/{id}/close', path));
      return;
    case 'archive':
      await unwrap(() => api.POST('/api/v1/arrests/{id}/archive', path));
      return;
    case 'delete':
      await unwrap(() => api.DELETE('/api/v1/arrests/{id}', path));
      return;
  }
}

/** Restores a deleted arrest (arrest.delete): the Undo after a delete. */
export const restoreArrest = (id: string) =>
  unwrap(() => api.POST('/api/v1/arrests/{id}/restore', { params: { path: { id } } }));

// What the record tells the list through the history entry's state (never the URL): the arrest just deleted, so the
// list can say so and offer Undo.
declare module '@tanstack/history' {
  interface HistoryState {
    arrestDeleted?: { id: string; recordNumber: number };
  }
}
