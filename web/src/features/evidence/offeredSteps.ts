// What a disposition request offers the user now (roadmap 1.11, D14 to D16; PR 10b), decided in one place from the request as the server
// told it: who may sign as case officer, record the prosecutor's sign-off, decide or carry an item out is the server's own answer for this
// reader, never worked out here.
// The rest follows the permissions and the state of each item, so nobody is offered a step that is sure to be refused.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { seenItems, type Disposition, type DispositionItem } from './dispositionApi';

export type Step =
  'signOffAsCaseOfficer' | 'recordProsecutor' | 'approve' | 'deny' | 'carryOut' | 'change' | 'remove' | 'cancel';

/** The step, and the items it may name; `change` and `cancel` are about the whole request. */
export interface OfferedStep {
  step: Step;
  items: DispositionItem[];
}

export const isOpen = (d: Pick<Disposition, 'status'>) => d.status === 'Requested' || d.status === 'Approved';

/** The item's approval still counts. */
export const isApproved = (item: DispositionItem) => item.decisions.some((x) => x.stands && x.approved);

/** The user asked for it: opened the request or set any version of its terms. Only to say why; the server says what they may do. */
export const askedForIt = (d: Disposition, userId: string) =>
  d.requestedByUserId === userId || [d.terms, ...d.earlierTerms].some((t) => t.recordedByUserId === userId);

/** Carried out in part: its terms are fixed from then on. */
export const partCarriedOut = (d: Pick<Disposition, 'items'>) => seenItems(d).some((i) => i.state === 'CarriedOut');

/** An item still on it is told by its tag alone: the request waits for a custodian of records (roadmap 1.20). */
export const waitsOnLegalHold = (d: Pick<Disposition, 'items'>) => d.items.some((i) => i.tagOnly);

export function offeredSteps(d: Disposition, user: CurrentUser): OfferedStep[] {
  if (!isOpen(d)) return [];
  const custody = hasPermission(user, Permissions.evidenceCustody);
  const approves = hasPermission(user, Permissions.evidenceApproveDisposition);
  // A destruction its witness has not confirmed keeps its item as it is, and the request from being changed or cancelled.
  const seen = seenItems(d);
  const open = seen.filter((i) => i.state === 'Open' && !i.outcome?.awaitsWitness);
  const awaitsWitness = seen.some((i) => i.outcome?.awaitsWitness);
  const steps: OfferedStep[] = [];
  const offer = (step: Step, items: DispositionItem[]) => {
    if (items.length > 0) steps.push({ step, items });
  };
  // Sign-offs are given on a destruction that waits for its witness too: where the rules came to ask for one since, or its approval was
  // set aside, nothing goes on without them.
  offer(
    'signOffAsCaseOfficer',
    seen.filter((i) => i.callerMaySignAsCaseOfficer),
  );
  offer(
    'recordProsecutor',
    seen.filter((i) => i.callerMayRecordProsecutor),
  );
  const mayDecide = open.filter((i) => i.callerMayDecide);
  // An item may be denied whatever stands in its way, and approved only once nothing does.
  offer(
    'approve',
    mayDecide.filter((i) => i.signOffsNeeded.length === 0 && i.blockers.length === 0),
  );
  offer('deny', mayDecide);
  offer(
    'carryOut',
    open.filter((i) => i.callerMayCarryOut),
  );
  if (custody && !awaitsWitness && !partCarriedOut(d) && !d.partNotShown && !d.wordsWithheld) offer('change', open);
  // The last item is not taken off a request nothing of which was carried out: it is cancelled. Some may be out of sight.
  // One that waits for its witness is still on it, so it counts as left.
  const left = d.items.filter((i) => i.tagOnly || i.state === 'Open').length;
  if (custody && (left > 1 || partCarriedOut(d) || d.partNotShown)) offer('remove', open);
  // Cancelling would end what was asked for an item under a legal hold, which waits for a custodian of records.
  if ((custody || approves) && !awaitsWitness && !waitsOnLegalHold(d)) steps.push({ step: 'cancel', items: [] });
  return steps;
}

/** Why somebody who approves disposals is offered no decision on a request that waits for one, or undefined. */
export function whyNoDecision(d: Disposition, user: CurrentUser): string | undefined {
  if (!isOpen(d) || !hasPermission(user, Permissions.evidenceApproveDisposition)) return undefined;
  if (waitsOnLegalHold(d)) return 'An item here is under a legal hold, so a custodian of records decides the request.';
  const waiting = seenItems(d).filter((i) => i.state === 'Open' && !i.outcome?.awaitsWitness && !isApproved(i));
  if (waiting.length === 0 || waiting.some((i) => i.callerMayDecide)) return undefined;
  if (d.partNotShown) return 'Part of this request is out of your sight, so someone who sees all of it decides.';
  return askedForIt(d, user.userId)
    ? 'You asked for this, so someone else approves or denies it.'
    : 'You had a part in these items (putting them on the request, their custody, a sign-off, or the end of a hold on them), so someone else approves or denies this.';
}

/** Whether an item needs the prosecutor's sign-off that this custodian may not record, for the part they had in its disposal. */
export const leavesProsecutorToOthers = (d: Disposition, user: CurrentUser) =>
  isOpen(d) &&
  hasPermission(user, Permissions.evidenceCustody) &&
  seenItems(d).some(
    (i) => i.state === 'Open' && i.signOffsNeeded.includes('Prosecutor') && !i.callerMayRecordProsecutor,
  );
