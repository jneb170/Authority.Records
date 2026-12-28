// What the item's page offers, decided in one place from the user's permissions, the item's state and, for an act that only
// one person may answer, the chain. It mirrors the server's custody rules (EvidenceChainReplay, EvidenceBatchActs); the
// server still decides each act and refuses what it must, and its refusal is shown as it comes.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { EvidenceChain, EvidenceItem } from './api';
import type { BatchKind } from './CustodyActForm';

export interface ItemOffers {
  /** The acts the custody form offers, in the order a person most often wants them. */
  kinds: BatchKind[];
  /** The hand-off on its way to the user, which they record receiving. */
  receive: string | undefined;
  /** The act waiting for the user's confirmation as its witness. */
  witness: string | undefined;
  /** Whether the user may change the notes: a custodian, or the submitter while it waits to be accepted. */
  canEditNotes: boolean;
  /** Whether the user may ask to reclassify the item (D2). */
  reclassify: boolean;
  /** The reclassification waiting for an answer the user may give: anyone who may approve but the person who asked. */
  answerReclassification: string | undefined;
}

export function itemOffers(item: EvidenceItem, chain: EvidenceChain | undefined, user: CurrentUser): ItemOffers {
  const me = user.userId;
  const custody = hasPermission(user, Permissions.evidenceCustody);
  const intake = hasPermission(user, Permissions.evidenceIntake);
  const approve = hasPermission(user, Permissions.evidenceApproveDisposition);
  const recordedBy = (eventId: string | null) => chain?.events.find((e) => e.id === eventId)?.recordedByUserId;
  const missingReported = Boolean(item.pendingMissingEventId);
  // Recorded as destroyed, and waiting for its witness: nothing else is done with it until they confirm it, or a correction
  // sets it aside.
  const awaitsDestructionWitness = item.status === 'InStorage' && Boolean(item.disposedKind);
  const kinds: BatchKind[] = [];

  switch (item.status) {
    case 'Submitted': {
      // Waiting in a drop locker or for the custodian it was handed to; or sent back to its submitter (D5).
      const awaitsAcceptance = Boolean(item.locationId) || Boolean(item.pendingReceiverUserId);
      if (awaitsAcceptance) {
        const mayAnswer =
          custody &&
          item.submittedByUserId !== me &&
          (!item.pendingReceiverUserId || item.pendingReceiverUserId === me);
        const witnessed = !item.intakeWitnessUserId || Boolean(item.intakeWitnessConfirmedAtUtc);
        if (mayAnswer && witnessed) kinds.push('Accepted');
        if (mayAnswer) kinds.push('Rejected');
      } else {
        // Sent back to its submitter: they submit it again, or a custodian takes it from them in person.
        if (intake && item.holderUserId === me && item.submittedByUserId === me) kinds.push('Resubmitted');
        const witnessed = !item.intakeWitnessUserId || Boolean(item.intakeWitnessConfirmedAtUtc);
        if (custody && item.submittedByUserId !== me && witnessed) kinds.push('Accepted');
      }
      break;
    }
    case 'InStorage':
      if (custody && !missingReported && !awaitsDestructionWitness) kinds.push('Moved', 'CheckedOut');
      break;
    case 'CheckedOut':
      if (!missingReported) {
        // A custodian checks it in from whoever has it, an outside party too; an agency user records it back from a party.
        if (custody) kinds.push('CheckedIn');
        if (item.holderPartyCode) {
          if (intake) kinds.push('ReturnedFromParty');
        } else if (intake && item.holderUserId === me) kinds.push('HandedOver');
      }
      // A checkout's due date may be extended while a missing report waits, as the server allows.
      if (custody && item.dueOn) kinds.push('CheckoutExtended');
      break;
    case 'InTransit':
      if (!missingReported) {
        // Only its giver withdraws a hand-off waiting to be received (D7).
        if (intake && item.pendingHandOffEventId && recordedBy(item.pendingHandOffEventId) === me)
          kinds.push('Withdrawn');
      }
      if (custody && item.dueOn) kinds.push('CheckoutExtended');
      break;
    default:
      break;
  }
  // Recounted or resealed where someone of the agency has it, one change of its values or class at a time.
  const changeWaits = Boolean(item.pendingWitnessEventId) || Boolean(item.pendingReclassificationEventId);
  if (
    custody &&
    !missingReported &&
    !awaitsDestructionWitness &&
    !changeWaits &&
    (item.status === 'InStorage' || (item.status === 'CheckedOut' && item.holderUserId))
  )
    kinds.push('Recounted', 'Resealed');
  const inCustody = ['InStorage', 'InTransit', 'CheckedOut'].includes(item.status) && !awaitsDestructionWitness;
  if (custody && !missingReported && inCustody) kinds.push('ReportedMissing');
  // Someone other than the person who reported it confirms it missing, and never the person who has it or to whom it is
  // on its way.
  if (
    approve &&
    item.pendingMissingEventId &&
    chain &&
    recordedBy(item.pendingMissingEventId) !== me &&
    item.holderUserId !== me &&
    item.pendingReceiverUserId !== me
  )
    kinds.push('MissingConfirmed');
  // An item written off may turn up after all; no other disposed item comes back.
  const writtenOff = item.status === 'Disposed' && item.disposedKind === 'WrittenOff';
  if (custody && (item.status === 'Missing' || writtenOff || (missingReported && item.status !== 'InTransit')))
    kinds.push('Found');

  const waitingOnMe = (eventId: string | null, userId: string | null) =>
    eventId && userId === me ? eventId : undefined;
  return {
    kinds,
    receive:
      // An item reported missing is not received until the report is answered.
      intake && item.status === 'InTransit' && !missingReported
        ? waitingOnMe(item.pendingHandOffEventId, item.pendingReceiverUserId)
        : undefined,
    witness: intake ? waitingOnMe(item.pendingWitnessEventId, item.pendingWitnessUserId) : undefined,
    reclassify: custody && inCustody && !changeWaits,
    answerReclassification:
      approve &&
      item.pendingReclassificationEventId &&
      chain &&
      recordedBy(item.pendingReclassificationEventId) !== me &&
      item.status !== 'Missing' &&
      item.status !== 'Disposed'
        ? item.pendingReclassificationEventId
        : undefined,
    canEditNotes: custody || (intake && item.submittedByUserId === me && item.status === 'Submitted'),
  };
}
