// What each event of a chain offers (chainActs), mirroring the server's rules for corrections and receipts.
import { describe, expect, it } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { correctionOffer, mayPrintReceipt } from './chainActs';
import type { CustodyKind } from './labels';
import { anEvent } from './testEvidence';

const user = (userId: string, ...permissions: string[]) => ({ userId, permissions }) as unknown as CurrentUser;
const custodian = user('tech', 'evidence.read', 'evidence.custody', 'records.print');
const event = (kind: CustodyKind, over: Parameters<typeof anEvent>[0] = {}) =>
  anEvent({ id: `ev-${kind}`, sequence: 5, kind, recordedByUserId: 'tech', ...over });
const offer = (e: ReturnType<typeof anEvent>, ...rest: ReturnType<typeof anEvent>[]) =>
  correctionOffer(e, [e, ...rest], custodian);

describe('correctionOffer', () => {
  it('sets a movement aside, or says where it went, among the places its act puts an item', () => {
    expect(offer(event('Moved'))).toEqual({ setAside: true, goesTo: 'storage' });
    expect(offer(event('CheckedOut', { dueOn: '2026-12-20' }))).toEqual({ setAside: true, goesTo: 'handOff' });
    expect(offer(event('HandedOver', { dueOn: '2026-12-20' }))).toEqual({ setAside: true, goesTo: 'handOff' });
    // Handed to a colleague, it recorded no due date, and an outside party must have one.
    expect(offer(event('HandedOver'))).toEqual({ setAside: true, goesTo: 'colleague' });
    expect(offer(event('Rejected'))).toEqual({ setAside: true, goesTo: undefined });
    expect(offer(event('CheckoutExtended'))).toEqual({ setAside: true, goesTo: undefined });
  });

  it('never sets the submission, the acceptance or the find of an item written off aside', () => {
    expect(offer(event('Submitted'))).toEqual({ setAside: false, goesTo: 'dropOff' });
    expect(offer(event('Accepted'))).toEqual({ setAside: false, goesTo: 'storage' });
    expect(offer(event('Found'))).toEqual({ setAside: true, goesTo: 'storage' });
    const writtenOff = event('WrittenOff', { sequence: 3 });
    const correction = event('Corrected', { sequence: 4 });
    expect(offer(event('Found'), writtenOff, correction)).toEqual({ setAside: false, goesTo: 'storage' });
  });

  it('leaves what a second person answered, a receipt, a withdrawal and a disposal in effect as they are', () => {
    for (const kind of ['WitnessConfirmed', 'ReclassifyRefused', 'Received', 'Withdrawn', 'Corrected', 'Sold'] as const)
      expect(offer(event(kind)), kind).toBeUndefined();
    const recount = event('Recounted');
    expect(offer(recount)).toEqual({ setAside: true, goesTo: undefined });
    const confirmed = event('WitnessConfirmed', { sequence: 6, refersToEventId: recount.id });
    expect(offer(recount, confirmed)).toBeUndefined();
    // A destruction takes effect once its witness confirms it.
    const destroyed = event('Destroyed', { witnessUserId: 'inv' });
    expect(offer(destroyed)).toEqual({ setAside: true, goesTo: undefined });
    expect(offer(destroyed, { ...confirmed, refersToEventId: destroyed.id })).toBeUndefined();
  });

  it('corrects an event once, a hand-off only by who recorded it, and nothing without evidence.custody', () => {
    expect(offer(event('Moved', { correctedByEventId: 'ev-9' }))).toBeUndefined();
    expect(offer(event('Moved', { recordedByUserId: 'inv' }))).toBeDefined();
    expect(offer(event('HandedOver', { recordedByUserId: 'inv' }))).toBeUndefined();
    const moved = event('Moved');
    expect(correctionOffer(moved, [moved], user('tech', 'evidence.read', 'evidence.intake'))).toBeUndefined();
  });
});

describe('mayPrintReceipt', () => {
  const to = (over: object) => ({
    locationId: null,
    locationPath: null,
    userId: null,
    userName: null,
    userNumber: null,
    partyCode: null,
    partyPersonName: null,
    partyPersonNumber: null,
    ...over,
  });
  const out = event('CheckedOut', { to: to({ userId: 'inv' }) });
  const nobody = { holderUserId: null };
  const may = (e: typeof out, events = [e], who = custodian, item: { holderUserId: string | null } = nobody) =>
    mayPrintReceipt(e, events, item, who);

  it('prints for a hand-off to someone else, not for one taken by who recorded it', () => {
    expect(may(out)).toBe(true);
    expect(may(event('CheckedOut', { to: to({ userId: 'tech' }) }))).toBe(false);
    expect(may(event('HandedOver', { to: to({ partyCode: 'LAB', partyPersonName: 'Lee' }) }))).toBe(true);
    expect(may(event('ReleasedToOwner'))).toBe(true);
    expect(may(event('ReleasedToOwner', { recipientNotShown: true }))).toBe(false);
    expect(may(event('Moved', { to: to({ locationId: 'loc' }) }))).toBe(false);
  });

  it('prints for none withdrawn or set aside, and follows a correction of whom it went to', () => {
    const withdrawn = event('Withdrawn', { sequence: 6, refersToEventId: out.id });
    expect(may(out, [out, withdrawn])).toBe(false);
    const corrected = { ...out, correctedByEventId: 'ev-c' };
    const correction = (over: object) => anEvent({ id: 'ev-c', sequence: 7, kind: 'Corrected', ...over });
    expect(may(corrected, [corrected, correction({})])).toBe(false);
    expect(may(corrected, [corrected, correction({ to: to({ partyCode: 'LAB' }) })])).toBe(true);
    expect(may(corrected, [corrected, correction({ to: to({ userId: 'tech' }) })])).toBe(false);
  });

  it('prints for a custodian, who recorded it and who has the item, with records.print', () => {
    const print = (id: string) => user(id, 'evidence.read', 'evidence.intake', 'records.print');
    expect(may(out, [out], print('inv'), { holderUserId: 'inv' })).toBe(true);
    expect(may(out, [out], print('tech'))).toBe(true);
    expect(may(out, [out], print('someone'))).toBe(false);
    expect(may(out, [out], user('tech', 'evidence.read', 'evidence.custody'))).toBe(false);
  });
});
