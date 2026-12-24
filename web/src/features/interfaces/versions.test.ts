// The words and the comparisons of roadmap 1G.0 PR 15b, on their own: two versions of a mapping or of a rule, a run on recent messages, and
// what was sent against what is due.
import { QueryClient } from '@tanstack/react-query';
import { canHelp, differenceText, fieldsText, headline, restText, standingText } from './againstDue';
import type { SentAgainstDue, SentDifference } from './ledger';
import { mappingChanged, mappingKeys, type MappingLine, type OnRecent, type RecentMessage } from './mappingApi';
import { linesOf } from './matching';
import { comesOut, recentHeadline, recentTotals } from './recent';
import { aRule, arrestForBooking, mapping as aVersion } from './testConnection';
import { aMapping, ourFields } from './testMapping';
import { comparedAtFirst } from './VersionChanges';
import { matchChanges, matchText, ruleChanges } from './versions';

const copy = (to: string, from: string): MappingLine => ({ to, change: 'Copy', from: [from] });

describe('two versions of a mapping', () => {
  it('lists what is added, taken away and made another way, in our fields’ order, and nothing that is the same', () => {
    const before = linesOf([copy('title', 'Nature'), copy('reference', 'Ref'), copy('note', 'Remark')]);
    const after = linesOf([
      copy('kind', 'Type'),
      copy('reference', 'Ref'),
      { to: 'title', change: 'Split', from: ['Nature'], separator: ',', part: 2 },
      copy('gone-field', 'X'),
    ]);
    const changes = matchChanges(ourFields, before, after);
    expect(changes.map((c) => [c.field.key, matchText(c.field, c.before), matchText(c.field, c.after)])).toEqual([
      ['kind', 'Not matched', 'Type: copy as it is'],
      ['title', 'Nature: copy as it is', 'Nature: part 2 between “,”'],
      ['note', 'Remark: copy as it is', 'Not matched'],
    ]);
  });

  it('says a field whose typed name was taken out is not matched, before the box is left', () => {
    const live = linesOf([copy('title', 'Nature')]);
    const said = (line: MappingLine) =>
      matchChanges(ourFields, live, linesOf([line])).map((c) => matchText(c.field, c.after));
    expect(said(copy('title', ''))).toEqual(['Not matched']);
    expect(said({ to: 'title', change: 'Constant', from: [], value: 'A call' })).toEqual(['Always “A call”']);
  });

  it('is read again when another one changed: the live one has ended once a draft is live', async () => {
    const queryClient = new QueryClient();
    const [ended, live] = [
      aMapping({ version: { id: 'v1', status: 'Live' } }),
      aMapping({ version: { id: 'v2', status: 'Live' } }),
    ];
    queryClient.setQueryData(mappingKeys.mapping('c', 'v1'), ended);
    queryClient.setQueryData(mappingKeys.mapping('other', 'v3'), ended);
    await mappingChanged(queryClient, 'c', live);
    const isOld = (id: string, version: string) =>
      queryClient.getQueryState(mappingKeys.mapping(id, version))?.isInvalidated;
    expect([isOld('c', 'v1'), isOld('c', 'v2'), isOld('other', 'v3')]).toEqual([true, false, false]);
    expect(queryClient.getQueryData(mappingKeys.mapping('c', 'v2'))).toBe(live);
  });

  it('is compared with the live one at first, or with the one it was copied from while none is live', () => {
    const [v1, v2, v3] = [
      aVersion({ id: 'v1', number: 1, status: 'Earlier' }),
      aVersion({ id: 'v2', number: 2, status: 'Live' }),
      aVersion({ id: 'v3', number: 3, status: 'Draft', copiedFromNumber: 1 }),
    ];
    expect(comparedAtFirst([v3, v2, v1], v3)).toBe(v2);
    expect(comparedAtFirst([v3, v1], v3)).toBe(v1);
    expect(comparedAtFirst([v3, v2, v1], v2)).toBeUndefined();
    expect(comparedAtFirst([v1], v1)).toBeUndefined();
  });
});

describe('two versions of a rule', () => {
  it('says each slot that is not the same, both ways', () => {
    const live = aRule({ heldBackFields: ['height'] });
    const other = aRule({
      trigger: 'Approved',
      triggerName: 'the report of such an arrest is approved',
      facilityId: 'j1',
      facilityName: 'County Detention Center',
      heldBackFields: ['weight', 'shoe-size'],
    });
    expect(ruleChanges(other, live, arrestForBooking)).toEqual([
      'Sent when the report of such an arrest is approved',
      'Only for County Detention Center',
      'Also leaves out Weight, shoe-size',
      'Also sends Height',
    ]);
    expect(ruleChanges(live, other, arrestForBooking)[1]).toBe('For any jail');
    expect(ruleChanges(live, aRule({ number: 7, heldBackFields: ['height'] }), arrestForBooking)).toEqual([]);
  });
});

const run = (change: Partial<OnRecent> = {}): OnRecent => ({
  mappingId: 'm',
  number: 4,
  comparedWith: 3,
  messages: 10,
  oldestUtc: '2026-12-20T15:00:00',
  mapped: 10,
  held: 0,
  skipped: 0,
  notRead: 0,
  same: 10,
  different: 0,
  heldOnlyNow: 0,
  heldOnlyLive: 0,
  fields: [],
  heldFor: [],
  examples: [],
  leftOut: 0,
  ...change,
});

it('says which fields differ, that nobody knows, or that only a later message could differ', () => {
  const text = (fields: string[] | null, recordVoided = false, toldItIsOff = false) =>
    fieldsText({ fields, recordVoided, toldItIsOff });
  expect(text(['Charges', 'Weight'])).toBe('Charges, Weight');
  expect(text(null)).toBe('Not known: what was sent is no longer kept');
  expect(text([])).toBe('Nothing, but they may have a later message that says something else');
  // What was sent may well be kept: that it was voided is what they are to be told, and no field.
  expect(text(null, true)).toBe('It was voided');
  expect(text(null, false, true)).toBe('They were told that it was voided, and it is not any more');
});

describe('a run on recent messages', () => {
  it.each([
    [{ messages: 0, same: 0, oldestUtc: null }, 'info', 'There is no recent message to try it on'],
    [{ messages: 0, same: 0, oldestUtc: null, leftOut: 3 }, 'info', 'There is no recent message you may try it on'],
    [{}, 'success', 'All 10 recent messages come out as with version 3, live now'],
    [{ messages: 1, same: 1 }, 'success', 'The recent message comes out as with version 3, live now'],
    [{ same: 6, different: 4 }, 'info', '4 of 10 recent messages come out another way than with version 3'],
    [{ same: 9, heldOnlyLive: 1 }, 'info', '1 of 10 recent messages comes out another way than with version 3'],
    [
      { same: 5, different: 3, heldOnlyNow: 2, held: 2 },
      'warning',
      '2 of 10 recent messages would be held that version 3 takes',
    ],
    [{ notRead: 10, same: 0 }, 'warning', 'None of the 10 recent messages could be read'],
    [{ comparedWith: null, same: 0, held: 3 }, 'warning', '3 of 10 recent messages would be held for a person'],
    [{ comparedWith: null, same: 0 }, 'success', 'All 10 recent messages are taken'],
  ])('says %j first', (change, kind, title) => {
    expect(recentHeadline(run(change))).toEqual({ kind, title });
  });

  it('counts nothing that there is none of', () => {
    expect(recentTotals(run())).toEqual([['The same', 10]]);
    expect(recentTotals(run({ same: 0, different: 4, heldOnlyNow: 5, notRead: 1 }))).toEqual([
      ['The same', 0],
      ['Another way', 4],
      ['Held only by version 4', 5],
      ['Could not be read', 1],
    ]);
    expect(recentTotals(run({ comparedWith: null, mapped: 8, held: 2, same: 0 }))).toEqual([
      ['Taken', 8],
      ['Held for a person', 2],
    ]);
  });

  it('says of a message what becomes of it by each version', () => {
    const message = (change: Partial<RecentMessage>): RecentMessage => ({
      messageId: 'a',
      receivedUtc: '2026-12-20T15:00:00',
      liveOutcome: 'Mapped',
      nowOutcome: 'Mapped',
      reason: null,
      changes: [],
      ...change,
    });
    const field = (item: number, key: string) => ({ item, field: key, name: key, live: null, now: 'x' });
    expect(comesOut(message({ nowOutcome: 'Held' }))).toBe('held by this version, taken by the live one');
    expect(comesOut(message({ liveOutcome: 'Held', nowOutcome: 'Held' }))).toBe('held by both');
    expect(comesOut(message({ liveOutcome: null, nowOutcome: 'Held' }))).toBe('would be held');
    expect(comesOut(message({ changes: [field(1, 'a'), field(2, 'a'), field(2, 'b')] }))).toBe('2 fields another way');
  });
});

const compared = (change: Partial<SentAgainstDue> = {}): SentAgainstDue => ({
  from: '2026-11-25',
  to: '2026-12-24',
  ruleNumber: 2,
  ruleLiveSinceUtc: '2026-12-01T15:00:00',
  compared: 41,
  asSent: 36,
  heldBack: 3,
  notForIt: 2,
  changedMeanwhile: 0,
  differences: [],
  records: [],
  notListed: 0,
  closedLeftOut: false,
  ...change,
});

describe('what was sent against what is due', () => {
  it('says first whether something is wrong', () => {
    expect(headline(compared(), 'Jail').title).toBe('Jail has what it should');
    expect(headline(compared({ ruleNumber: null }), 'Jail')).toEqual({
      kind: 'info',
      title: 'No rule is live, so nothing is due to go to Jail',
    });
    expect(headline(compared({ compared: 0 }), 'Jail').title).toBe('No arrest was made or sent on these days');
    // One that changed as it was read is in no other number, and nobody can say of it that all is well.
    expect(headline(compared({ compared: 0, changedMeanwhile: 1 }), 'Jail')).toEqual({
      kind: 'info',
      title: '1 arrest could not be compared',
    });
    expect(headline(compared({ changedMeanwhile: 2 }), 'Jail')).toEqual({
      kind: 'info',
      title: 'Jail has what it should of 41 arrests, and 2 more could not be compared',
    });
    const one = compared({ compared: 1, differences: [{ difference: 'NeverSent', records: 1 }] });
    expect(headline(one, 'Jail')).toEqual({ kind: 'warning', title: '1 of 1 arrest is not as it should be at Jail' });
    const more = compared({
      differences: [
        { difference: 'HeldBackNow', records: 1 },
        { difference: 'OutOfDate', records: 2 },
      ],
    });
    expect(headline(more, 'Jail').title).toBe('3 of 41 arrests are not as they should be at Jail');
  });

  it('tells of the rest, and of nothing there is none of', () => {
    expect(restText(compared())).toBe(
      'Compared with version 2 of the rule, by the arrests as they are now. 36 there as they would go now; 3 held back, and not there; 2 not for the rule, and not there.',
    );
    expect(restText(compared({ asSent: 0, heldBack: 0, notForIt: 0 }))).toBe(
      'Compared with version 2 of the rule, by the arrests as they are now.',
    );
  });

  it('offers to send again only what sending mends', () => {
    const d = (change: Partial<SentDifference>) =>
      canHelp({ difference: 'OutOfDate', standing: 'NothingDue', ...change });
    expect([d({}), d({ difference: 'NeverSent', standing: 'Failed' })]).toEqual([true, true]);
    expect([
      d({ standing: 'Waiting' }),
      d({ difference: 'HeldBackNow' }),
      d({ difference: 'NoLongerSent' }),
      d({ difference: 'NameRecordDiffers' }),
    ]).toEqual([false, false, false, false]);
  });

  it('has words for each difference and each standing', () => {
    expect(Object.values(differenceText).map((t) => t.title('Jail'))).toHaveLength(5);
    const standing = (change: Partial<SentDifference>) => standingText({ ...change } as SentDifference);
    expect(standing({ standing: 'Failed', failedBecause: 'Not one of our codes.' })).toBe(
      'Failed. Not one of our codes.',
    );
    expect(standing({ difference: 'OutOfDate', standing: 'Waiting' })).toBe('Waits to go by itself');
    // Nothing is left to send of it, so the look it waits for sends nothing.
    expect(standing({ difference: 'NoLongerSent', standing: 'Waiting' })).toBe('Waits to be looked at again');
  });
});
