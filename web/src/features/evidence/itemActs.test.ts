// What the item's page offers (itemActs): the acts the item's state allows to the user's permissions, mirroring the server's
// custody rules, and what waits on the user to confirm.
import { describe, expect, it } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { itemOffers } from './itemActs';
import { anEvent, anItem } from './testEvidence';

const user = (userId: string, ...permissions: string[]) => ({ userId, permissions }) as unknown as CurrentUser;
const custodian = user('tech', 'evidence.read', 'evidence.intake', 'evidence.custody');
const officer = user('officer', 'evidence.read', 'evidence.intake');
const approver = user('boss', 'evidence.read', 'evidence.intake', 'evidence.custody', 'evidence.approve-disposition');
const chain = (...events: ReturnType<typeof anEvent>[]) => ({ itemId: anItem().id, tagNumber: 'E26-00042', events });

describe('itemOffers', () => {
  it('offers a custodian acceptance or rejection of a submission in a drop locker, not its submitter', () => {
    const item = anItem({ status: 'Submitted', locationId: 'loc-drop', locationPath: 'Drop lockers' });
    expect(itemOffers(item, undefined, custodian).kinds).toEqual(['Accepted', 'Rejected']);
    const own = user('officer', 'evidence.read', 'evidence.intake', 'evidence.custody');
    expect(itemOffers(item, undefined, own).kinds).toEqual([]);
  });

  it('waits for the intake witness before acceptance, and leaves a hand-off to the custodian it names', () => {
    const witnessed = anItem({ status: 'Submitted', locationId: 'loc-drop', intakeWitnessUserId: 'inv' });
    expect(itemOffers(witnessed, undefined, custodian).kinds).toEqual(['Rejected']);
    const handed = anItem({ status: 'Submitted', locationId: null, pendingReceiverUserId: 'other-tech' });
    expect(itemOffers(handed, undefined, custodian).kinds).toEqual([]);
  });

  it('offers a submission sent back to its submitter to them, to submit again, or to a custodian, to take in person', () => {
    const rejected = anItem({ status: 'Submitted', locationId: null, holderUserId: 'officer' });
    expect(itemOffers(rejected, undefined, officer).kinds).toEqual(['Resubmitted']);
    expect(itemOffers(rejected, undefined, custodian).kinds).toEqual(['Accepted']);
    // Its witness confirms first, as at the drop locker.
    const unwitnessed = { ...rejected, intakeWitnessUserId: 'inv', intakeWitnessConfirmedAtUtc: null };
    expect(itemOffers(unwitnessed, undefined, custodian).kinds).toEqual([]);
  });

  it('offers a stored item’s moves and checkouts to a custodian, and nothing to an officer', () => {
    expect(itemOffers(anItem(), undefined, custodian).kinds).toEqual([
      'Moved',
      'CheckedOut',
      'Recounted',
      'Resealed',
      'ReportedMissing',
    ]);
    expect(itemOffers(anItem(), undefined, officer).kinds).toEqual([]);
  });

  it('offers a holder the hand-over, a custodian the check-in, and only a return from an outside party', () => {
    const mine = anItem({ status: 'CheckedOut', holderUserId: 'officer', dueOn: '2026-12-30' });
    expect(itemOffers(mine, undefined, officer).kinds).toEqual(['HandedOver']);
    expect(itemOffers(mine, undefined, custodian).kinds).toEqual([
      'CheckedIn',
      'CheckoutExtended',
      'Recounted',
      'Resealed',
      'ReportedMissing',
    ]);
    const atLab = anItem({ status: 'CheckedOut', holderPartyCode: 'LAB', dueOn: '2026-12-30' });
    expect(itemOffers(atLab, undefined, officer).kinds).toEqual(['ReturnedFromParty']);
    // A custodian checks it in from the party in one step, as the server allows.
    expect(itemOffers(atLab, undefined, custodian).kinds).toEqual([
      'CheckedIn',
      'ReturnedFromParty',
      'CheckoutExtended',
      'ReportedMissing',
    ]);
  });

  it('lets only the giver withdraw a hand-off, and the receiver record receiving it', () => {
    const handOff = anEvent({ id: 'ev-out', sequence: 3, kind: 'HandedOver', recordedByUserId: 'officer' });
    const item = anItem({
      status: 'InTransit',
      holderUserId: 'officer',
      pendingReceiverUserId: 'inv',
      pendingHandOffEventId: 'ev-out',
    });
    expect(itemOffers(item, chain(handOff), officer).kinds).toContain('Withdrawn');
    const receiver = user('inv', 'evidence.read', 'evidence.intake');
    const offers = itemOffers(item, chain(handOff), receiver);
    expect(offers.kinds).not.toContain('Withdrawn');
    expect(offers.receive).toBe('ev-out');
    // Reported missing on its way: nobody receives or withdraws it until the report is answered.
    const reported = { ...item, pendingMissingEventId: 'ev-miss' };
    expect(itemOffers(reported, chain(handOff), receiver).receive).toBeUndefined();
    expect(itemOffers(reported, chain(handOff), officer).kinds).not.toContain('Withdrawn');
  });

  it('asks a second person to confirm a missing report, and offers its finding', () => {
    const report = anEvent({ id: 'ev-miss', kind: 'ReportedMissing', recordedByUserId: 'tech' });
    const item = anItem({ pendingMissingEventId: 'ev-miss' });
    expect(itemOffers(item, chain(report), approver).kinds).toEqual(['MissingConfirmed', 'Found']);
    const reporter = user('tech', 'evidence.read', 'evidence.custody', 'evidence.approve-disposition');
    expect(itemOffers(item, chain(report), reporter).kinds).toEqual(['Found']);
    expect(itemOffers(anItem({ status: 'Missing', locationId: null }), undefined, custodian).kinds).toEqual(['Found']);
    // The person who has it, or to whom it is on its way, does not confirm it missing.
    const held = anItem({ status: 'CheckedOut', holderUserId: 'boss', pendingMissingEventId: 'ev-miss' });
    expect(itemOffers(held, chain(report), approver).kinds).not.toContain('MissingConfirmed');
    // Only the extension of its due date goes on while the report waits, as the server allows.
    const out = anItem({
      status: 'CheckedOut',
      holderUserId: 'officer',
      dueOn: '2026-12-30',
      pendingMissingEventId: 'ev-miss',
    });
    expect(itemOffers(out, chain(report), custodian).kinds).toEqual(['CheckoutExtended', 'Found']);
    const coming = anItem({ status: 'InTransit', pendingReceiverUserId: 'boss', pendingMissingEventId: 'ev-miss' });
    expect(itemOffers(coming, chain(report), approver).kinds).not.toContain('MissingConfirmed');
  });

  it('leaves a destruction to its witness, and offers finding only of an item written off', () => {
    const destroyed = anItem({ disposedKind: 'Destroyed', pendingWitnessUserId: 'inv', pendingWitnessEventId: 'ev-9' });
    expect(itemOffers(destroyed, undefined, custodian).kinds).toEqual([]);
    expect(itemOffers(destroyed, undefined, user('inv', 'evidence.read', 'evidence.intake')).witness).toBe('ev-9');
    const writtenOff = anItem({ status: 'Disposed', locationId: null, disposedKind: 'WrittenOff' });
    expect(itemOffers(writtenOff, undefined, custodian).kinds).toEqual(['Found']);
    const sold = anItem({ status: 'Disposed', locationId: null, disposedKind: 'Sold' });
    expect(itemOffers(sold, undefined, custodian).kinds).toEqual([]);
  });

  it('asks the named witness to confirm, and lets the submitter edit the notes only while it waits', () => {
    const item = anItem({
      status: 'Submitted',
      locationId: 'loc-drop',
      pendingWitnessUserId: 'inv',
      pendingWitnessEventId: 'ev-1',
    });
    expect(itemOffers(item, undefined, user('inv', 'evidence.read', 'evidence.intake')).witness).toBe('ev-1');
    expect(itemOffers(item, undefined, officer).canEditNotes).toBe(true);
    expect(itemOffers(anItem(), undefined, officer).canEditNotes).toBe(false);
    expect(itemOffers(anItem(), undefined, custodian).canEditNotes).toBe(true);
  });

  it('takes one change of the values or the class at a time, and none of an item out to a party', () => {
    const waiting = anItem({ pendingWitnessUserId: 'inv', pendingWitnessEventId: 'ev-5' });
    expect(itemOffers(waiting, undefined, custodian).kinds).toEqual(['Moved', 'CheckedOut', 'ReportedMissing']);
    expect(itemOffers(waiting, undefined, custodian).reclassify).toBe(false);
    const asked = anItem({ pendingReclassificationEventId: 'ev-6' });
    expect(itemOffers(asked, undefined, custodian).kinds).not.toContain('Recounted');
    expect(itemOffers(asked, undefined, custodian).reclassify).toBe(false);
    expect(itemOffers(anItem(), undefined, custodian).reclassify).toBe(true);
    expect(itemOffers(anItem(), undefined, officer).reclassify).toBe(false);
    expect(itemOffers(anItem({ status: 'Submitted' }), undefined, custodian).reclassify).toBe(false);
  });

  it('leaves a reclassification to an approver who did not ask for it, once the item is not missing', () => {
    const request = anEvent({ id: 'ev-6', kind: 'ReclassifyRequested', recordedByUserId: 'tech' });
    const item = anItem({ pendingReclassificationEventId: 'ev-6' });
    expect(itemOffers(item, chain(request), approver).answerReclassification).toBe('ev-6');
    expect(itemOffers(item, chain(request), custodian).answerReclassification).toBeUndefined();
    const asker = user('tech', 'evidence.read', 'evidence.custody', 'evidence.approve-disposition');
    expect(itemOffers(item, chain(request), asker).answerReclassification).toBeUndefined();
    const missing = { ...item, status: 'Missing' as const };
    expect(itemOffers(missing, chain(request), approver).answerReclassification).toBeUndefined();
  });
});
