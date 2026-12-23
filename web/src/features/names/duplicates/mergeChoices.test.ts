// What the merge screen decides before it sends (classic retirement B9): the older record survives by default, the
// survivor keeps its own values unless it has none, the reviewer's picks decide the rest, and the words for the counts and
// for what the merge did. A withheld count (null) is never said as 0.
import type { MergeField, MergeResult, MergeSide } from './duplicatesApi';
import {
  contactsLeftText,
  defaultPick,
  defaultSurvivor,
  fieldsFromRetired,
  involvementsLeftText,
  linkedCounts,
  mergeResultText,
  ownCounts,
  pickOf,
  recordNumberOf,
} from './mergeChoices';

const side = (over: Partial<MergeSide> = {}): MergeSide => ({
  nameId: 'a',
  recordNumber: 10000,
  nameType: 'Person',
  displayName: 'Carter, Marcus',
  dateOfBirth: null,
  arrests: 2,
  citations: 0,
  filings: 1,
  involvements: 3,
  nibrsSegments: 1,
  photos: 1,
  attachments: 0,
  detailRows: 4,
  protectionOrders: null,
  warrants: null,
  fieldContacts: null,
  evidenceReturns: null,
  ...over,
});

const field = (key: string, firstIsEmpty: boolean, secondIsEmpty: boolean): MergeField => ({
  key,
  label: key,
  firstDisplay: firstIsEmpty ? null : `${key} 1`,
  secondDisplay: secondIsEmpty ? null : `${key} 2`,
  firstIsEmpty,
  secondIsEmpty,
});

describe('mergeChoices', () => {
  it('lets the older record, the lower number, survive by default', () => {
    expect(defaultSurvivor({ first: side({ recordNumber: 10005 }), second: side({ recordNumber: 10002 }) })).toBe(
      'second',
    );
    expect(defaultSurvivor({ first: side({ recordNumber: 10002 }), second: side({ recordNumber: 10005 }) })).toBe(
      'first',
    );
  });

  it("keeps the survivor's own value unless it has none and the other record has one", () => {
    expect(defaultPick(field('eye', false, false), 'first')).toBe('first');
    expect(defaultPick(field('eye', true, false), 'first')).toBe('second');
    expect(defaultPick(field('eye', true, true), 'first')).toBe('first');
    expect(defaultPick(field('eye', false, true), 'second')).toBe('first');
  });

  it("sends the fields whose retired record's value the reviewer kept", () => {
    const fields = [field('eye', true, false), field('hair', false, false), field('ssn', false, false)];
    // Survivor first: eye comes from the second by default, hair is picked from it, ssn stays the survivor's.
    expect(fieldsFromRetired(fields, 'first', { hair: 'second' })).toEqual(['eye', 'hair']);
    // A pick of the survivor's own value overrides the default.
    expect(fieldsFromRetired(fields, 'first', { eye: 'first' })).toEqual([]);
    // Survivor second: its own values unless picked otherwise.
    expect(fieldsFromRetired(fields, 'second', { ssn: 'first' })).toEqual(['ssn']);
    expect(pickOf(fields[0] as MergeField, 'second', {})).toBe('second');
  });

  it('says only the counts the server gave, never a withheld one as 0', () => {
    expect(linkedCounts(side())).toBe(
      '2 arrests, 0 citations, 1 filing, 3 report involvements, 1 NIBRS victim or offender',
    );
    expect(linkedCounts(side({ arrests: null, protectionOrders: 1, warrants: 2, fieldContacts: 1, nibrsSegments: 2 }))).toBe(
      '0 citations, 1 filing, 3 report involvements, 2 NIBRS victims and offenders, 1 protection order, 2 warrants, 1 field contact',
    );
    expect(
      linkedCounts(side({ arrests: null, citations: null, filings: null, involvements: null, nibrsSegments: null })),
    ).toBe('');
    // Evidence to give back to them (roadmap 1.11): said, as 0 too, to who works on it, and to nobody else that there is any.
    expect(
      [2, 0, null].map((evidenceReturns) =>
        linkedCounts(
          side({ arrests: null, citations: null, filings: null, involvements: null, nibrsSegments: null, evidenceReturns }),
        ),
      ),
    ).toEqual(['2 evidence returns', '0 evidence returns', '']);
    expect(ownCounts(side())).toBe('1 photo, 4 detail rows');
    // The agency's files (roadmap 1.8, D35): said when there are some; none is left unsaid, since the count leaves out
    // files the reviewer may not be told of.
    expect(ownCounts(side({ attachments: 1 }))).toBe('1 photo, 4 detail rows, 1 file of your agency’s');
    expect(ownCounts(side({ attachments: 2 }))).toBe('1 photo, 4 detail rows, 2 files of your agency’s');
  });

  it('says what the merge did, and the report links left on the retired record', () => {
    const result: MergeResult = {
      mergeId: 'm',
      survivorRecordNumber: 10000,
      retiredRecordNumber: 10002,
      fieldsTaken: 1,
      detailRowsMoved: 3,
      reportLinksMoved: 1,
      photosMoved: 0,
      involvementsLeft: 0,
      contactsLeft: 0,
    };
    expect(mergeResultText(result)).toBe(
      'No. 10002 is now kept read only and leads to No. 10000. 1 report link, 3 detail rows and 0 photos moved; ' +
        '1 field was taken from No. 10002.',
    );
    expect(involvementsLeftText(result)).toBeUndefined();
    expect(involvementsLeftText({ ...result, involvementsLeft: 2 })).toBe(
      '2 report links stay on No. 10002 because the same report already lists No. 10000 in that role.',
    );
    expect(contactsLeftText(result)).toBeUndefined();
    expect(contactsLeftText({ ...result, contactsLeft: 1 })).toBe(
      '1 organization contact stays naming No. 10002, because its organization already lists No. 10000 in that role ' +
        'or is No. 10000 itself.',
    );
    expect(contactsLeftText({ ...result, contactsLeft: 2 })).toBe(
      '2 organization contacts stay naming No. 10002, because their organizations already list No. 10000 in that role ' +
        'or are No. 10000 itself.',
    );
  });

  it('reads a typed record number, and nothing else', () => {
    expect(recordNumberOf(' 10002 ')).toBe(10002);
    for (const bad of ['', '0', '-3', '1.5', '1e4', '10002a', '1234567890123456'])
      expect(recordNumberOf(bad)).toBeUndefined();
  });
});
