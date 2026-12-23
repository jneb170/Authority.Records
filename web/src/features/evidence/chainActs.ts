// What each event of an item's chain offers (roadmap 1.11, D6 and D20): a correction, and the receipt of a hand-off. Decided in
// one place from the chain and the user, mirroring the server's rules (EvidenceChainReplay.CheckCorrection, EvidenceHandOff,
// EvidencePrintRules), so nobody is asked for a reason only to be refused; the server still decides, by replaying the chain.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { CustodyEvent, EvidenceItem } from './api';
import type { CustodyKind } from './labels';

/**
 * What a correction may say an act really did with the item: the places its kind of act puts one. `colleague` is a hand-off that
 * recorded no due date, which an outside party must have: it can only have gone to someone else in the agency.
 */
export type GoesTo = 'dropOff' | 'storage' | 'handOff' | 'colleague';

export interface CorrectionOffer {
  /** Whether the event may be set aside, as though it had not been recorded. */
  setAside: boolean;
  /** Where it may be said to have really gone, or undefined when the act names no place of its own to correct. */
  goesTo: GoesTo | undefined;
}

// A correction names only where the item went. Where it came from is where the acts before it left it, or the server would
// have refused the act: a wrong start is corrected on the act that put it there.
const destinations: Partial<Record<CustodyKind, GoesTo>> = {
  Submitted: 'dropOff',
  Resubmitted: 'dropOff',
  Accepted: 'storage',
  Moved: 'storage',
  CheckedIn: 'storage',
  Found: 'storage',
  CheckedOut: 'handOff',
  HandedOver: 'handOff',
};

/** Carried out on an approved request (EvidenceDisposals): two people decided it, so it stands once in effect. */
const disposals: CustodyKind[] = [
  'ReleasedToOwner',
  'Destroyed',
  'Sold',
  'Delivered',
  'Converted',
  'TransferredPermanently',
  'KeptByParty',
  'WrittenOff',
  'Retained',
];

/** Somebody's own act or a second person's answer: another act answers it, never a correction. */
const neverCorrected: CustodyKind[] = [
  'Corrected',
  'WitnessConfirmed',
  'MissingConfirmed',
  'ReclassifyConfirmed',
  'ReclassifyRefused',
  'Received',
  'Withdrawn',
];

/** What waits for a second person, and stands once they have answered. */
const answerable: CustodyKind[] = ['Recounted', 'Resealed', 'ReportedMissing', 'ReclassifyRequested'];
const answers: CustodyKind[] = ['WitnessConfirmed', 'MissingConfirmed', 'ReclassifyConfirmed', 'ReclassifyRefused'];

/** Acts only the person who recorded them corrects (D7). */
const ownActs: CustodyKind[] = ['CheckedOut', 'HandedOver', 'ReturnedFromParty'];

export function correctionOffer(
  event: CustodyEvent,
  events: readonly CustodyEvent[],
  user: CurrentUser,
): CorrectionOffer | undefined {
  const { kind } = event;
  if (!hasPermission(user, Permissions.evidenceCustody)) return undefined;
  if (event.correctedByEventId || neverCorrected.includes(kind)) return undefined;
  if (ownActs.includes(kind) && event.recordedByUserId !== user.userId) return undefined;
  const answered = events.some((e) => e.refersToEventId === event.id && answers.includes(e.kind));
  if (answerable.includes(kind) && answered) return undefined;
  if (disposals.includes(kind))
    return event.witnessUserId && !answered ? { setAside: true, goesTo: undefined } : undefined;
  const before = [...events]
    .filter((e) => e.sequence < event.sequence && e.kind !== 'Corrected')
    .sort((a, b) => b.sequence - a.sequence)[0];
  // The submission and the acceptance happened, wherever the item went; the find of an item written off may not be undone, which
  // would end its custody again on one person's word.
  const stands = kind === 'Submitted' || kind === 'Accepted' || (kind === 'Found' && before?.kind === 'WrittenOff');
  const goesTo = destinations[kind];
  return { setAside: !stands, goesTo: goesTo === 'handOff' && !event.dueOn ? 'colleague' : goesTo };
}

const handOffs: CustodyKind[] = ['CheckedOut', 'HandedOver', 'ReleasedToOwner'];

/**
 * Whether the receipt of this event prints for the user: a hand-off to someone else that stands, for a custodian, the person who
 * recorded it or whoever has the item now, with records.print.
 */
export function mayPrintReceipt(
  event: CustodyEvent,
  events: readonly CustodyEvent[],
  item: Pick<EvidenceItem, 'holderUserId'>,
  user: CurrentUser,
): boolean {
  if (!hasPermission(user, Permissions.recordsPrint) || !handOffs.includes(event.kind) || event.recipientNotShown)
    return false;
  if (events.some((e) => e.kind === 'Withdrawn' && e.refersToEventId === event.id)) return false;
  const correction = events.find((e) => e.id === event.correctedByEventId);
  // Set aside, or its correction is not in the chain as read.
  if (event.correctedByEventId && !correction?.from && !correction?.to) return false;
  const to = correction?.to ?? event.to;
  // Checked out to whoever recorded it: nobody handed it to anybody.
  if (event.kind !== 'ReleasedToOwner' && (!to || to.locationId || to.userId === event.recordedByUserId)) return false;
  return (
    hasPermission(user, Permissions.evidenceCustody) ||
    event.recordedByUserId === user.userId ||
    item.holderUserId === user.userId
  );
}
