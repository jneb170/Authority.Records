// The field mapper's and the crosswalk's rules in the browser: what a line starts as, what stops a save, what is sent, and
// which codes still need an answer.
import { answerRequest, choiceOf, choicesOf, rowKey, unansweredOf, valueProblem } from './codes';
import { matchSearch } from './listSearch';
import type { MappingLine } from './mappingApi';
import {
  clean,
  describeChange,
  firstLine,
  guessPattern,
  lineProblem,
  linesOf,
  missingRequired,
  readFrom,
  sameLines,
  sampleFileProblem,
  toRequest,
} from './matching';
import { pictured } from './MatchPicture';
import { headline } from './SampleTestScreen';
import { aList, anEntry, aPreview, ourFields } from './testMapping';
import { mapping as aVersion } from './testConnection';
import { chooseVersion } from './useMapping';

const [reference, occurred, kind, length, title] = ourFields as [
  (typeof ourFields)[0],
  (typeof ourFields)[0],
  (typeof ourFields)[0],
  (typeof ourFields)[0],
  (typeof ourFields)[0],
];

describe('a line', () => {
  it('starts as the change its field takes, a date with the pattern its examples are written in', () => {
    expect(firstLine(reference, 'Ref', ['A-1'])).toEqual({ to: 'reference', change: 'Copy', from: ['Ref'] });
    expect(firstLine(kind, 'Type', [])).toMatchObject({ change: 'Crosswalk' });
    expect(firstLine(occurred, 'When', ['7/4/2026 13:05'])).toMatchObject({ pattern: 'MonthDayYear24Hour' });
    expect(firstLine(occurred, 'When', ['soon'])).toMatchObject({ pattern: null });
  });

  it.each([
    [['2026-12-21T14:30', '2026-12-21 14:30:05Z'], 'Iso8601'],
    [['12/21/2026 2:30 PM'], 'MonthDayYear12Hour'],
    [['20261221143000', '202612211430'], 'Compact'],
    [['1798000000'], 'UnixSeconds'],
    [['12/21/2026 14:30', '2026-12-21T14:30'], undefined],
    [['21/12/2026 14:30'], undefined],
    [['5/12/2026 14:30', '21/12/2026 9:05'], undefined],
    [['2/30/2026 14:30'], undefined],
    [['12/21/2026 14:30 PM'], undefined],
    [['20261321143000'], undefined],
    [[], undefined],
  ])('reads the pattern of %j as %s', (examples, pattern) => {
    expect(guessPattern(examples)).toBe(pattern);
  });

  it('keeps its change when another field is chosen, and a date takes the new one’s pattern', () => {
    const tidy: MappingLine = { to: 'title', change: 'CaseAndSpacing', from: ['Name'], case: 'Title' };
    expect(readFrom(title, tidy, 'Title', [])).toEqual({ ...tidy, from: ['Title'] });
    const date: MappingLine = {
      to: 'occurred',
      change: 'DateTime',
      from: ['A'],
      pattern: 'Compact',
      timeZoneId: 'America/Denver',
    };
    expect(readFrom(occurred, date, 'B', ['2026-12-21T14:30'])).toMatchObject({
      pattern: 'Iso8601',
      timeZoneId: 'America/Denver',
    });
    expect(readFrom(occurred, date, 'B', [])).toMatchObject({ pattern: 'Compact' });
    expect(readFrom(occurred, date, 'B', ['21/12/2026 14:30'])).toMatchObject({ pattern: null });
  });

  it.each<[string, MappingLine, string | undefined]>([
    ['a copy of nothing', { to: 'title', change: 'Copy', from: [] }, 'Choose the field it is made from.'],
    [
      'one field combined',
      { to: 'title', change: 'Combine', from: ['A', ''] },
      'Choose two or more fields to combine.',
    ],
    [
      'a split with no separator',
      { to: 'title', change: 'Split', from: ['A'], part: 1 },
      'Enter the separator between the parts.',
    ],
    [
      'a split by position with no length',
      { to: 'title', change: 'Split', from: ['A'], start: 1, length: 0 },
      'The first character and how many are each 1 to 1000.',
    ],
    [
      'a date with no pattern',
      { to: 'occurred', change: 'DateTime', from: ['A'], pattern: null },
      'Choose how its dates are written.',
    ],
    [
      'tidying nothing',
      { to: 'title', change: 'CaseAndSpacing', from: ['A'], case: 'AsGiven' },
      'Choose a case, or what to tidy.',
    ],
    [
      'a fixed number out of range',
      { to: 'length', change: 'Constant', value: '1201' },
      'Enter a whole number, 0 to 1200.',
    ],
    ['a fixed code not ours', { to: 'kind', change: 'Constant', value: 'other' }, 'Choose one of our codes.'],
    ['a fixed value alone', { to: 'title', change: 'Constant', value: 'Import' }, undefined],
    ['a complete split', { to: 'title', change: 'Split', from: ['A'], separator: ',', part: 2 }, undefined],
  ])('says what is wrong with %s', (_, line, problem) => {
    const field = ourFields.find((f) => f.key === line.to);
    expect(field && lineProblem(field, line)).toBe(problem);
  });

  it('is told in words', () => {
    expect(describeChange(title, { to: 'title', change: 'Combine', from: ['A', 'B'] })).toBe(
      'Combined, with a space between',
    );
    expect(describeChange(kind, { to: 'kind', change: 'Constant', value: 'urgent' })).toBe('Always “Urgent”');
    expect(
      describeChange(length, { to: 'length', change: 'Units', from: ['H'], conversion: 'CentimetersToInches' }),
    ).toBe('Centimeters to inches');
  });

  it('is sent with its own settings only, and compares whatever the server leaves null', () => {
    const line: MappingLine = { to: 'title', change: 'Copy', from: ['T'], separator: ',', part: 2, value: 'x' };
    expect(clean(line)).toEqual({ to: 'title', change: 'Copy', from: ['T'] });
    const served: MappingLine = { ...line, separator: null, part: null, value: null, pattern: null };
    expect(sameLines(linesOf([line]), linesOf([served]))).toBe(true);
    expect(sameLines(linesOf([line]), linesOf([]))).toBe(false);
  });
});

it('sends the lines in our order, and names what a mapping still needs', () => {
  const lines = linesOf([
    { to: 'title', change: 'Copy', from: ['T'] },
    { to: 'gone', change: 'Copy', from: ['G'] },
    { to: 'reference', change: 'Copy', from: ['R'] },
  ]);
  expect(toRequest(ourFields, lines).map((l) => l.to)).toEqual(['reference', 'title']);
  // The note is required with the title.
  expect(missingRequired(ourFields, lines).map((f) => f.key)).toEqual(['note']);
  expect(missingRequired(ourFields, linesOf([])).map((f) => f.key)).toEqual(['reference']);
});

it('pictures each match from their field to ours, one the sample lacks included', () => {
  const lines = linesOf([
    { to: 'reference', change: 'Copy', from: ['Ref'] },
    { to: 'title', change: 'Combine', from: ['Ref', 'Gone'] },
  ]);
  expect(
    pictured(ourFields, lines, [
      { name: 'Ref', examples: [] },
      { name: 'Spare', examples: [] },
    ]),
  ).toEqual({
    left: ['Ref', 'Spare', 'Gone'],
    links: [
      { from: 0, to: 0 },
      { from: 0, to: 4 },
      { from: 2, to: 4 },
    ],
  });
});

it('takes a sample by its name, and refuses one the server would', () => {
  const file = (name: string, size: number) => ({ name, size, type: 'application/vnd.ms-excel' }) as File;
  expect(sampleFileProblem(file('calls.CSV', 10))).toBeUndefined();
  expect(sampleFileProblem(file('calls.xlsx', 10))).toBe('Choose a CSV, JSON or XML file.');
  expect(sampleFileProblem(file('calls.csv', 0))).toBe('This file is empty.');
  expect(sampleFileProblem(file('calls.csv', 1024 * 1024 + 1))).toMatch(/at most 1 MB/);
});

describe('which version a page works on', () => {
  const types = [
    { id: 'call-for-service/1', key: 'call-for-service', version: 1, name: 'Call' },
    { id: 'other/1', key: 'other', version: 1, name: 'Other' },
  ];
  const live = aVersion({ id: 'live', number: 1 });
  const draft = aVersion({ id: 'draft', number: 2, status: 'Draft' });
  const thrown = aVersion({ id: 'thrown', number: 3, status: 'Discarded' });

  it('is the one named, else the draft, else the live one, never a discarded one by itself', () => {
    expect(chooseVersion(types, [thrown, draft, live], {}).version?.id).toBe('draft');
    expect(chooseVersion(types, [thrown, live], {}).version?.id).toBe('live');
    expect(chooseVersion(types, [thrown], {}).version).toBeUndefined();
    expect(chooseVersion(types, [thrown, draft], { mapping: 'thrown' }).version?.id).toBe('thrown');
    expect(chooseVersion(types, [draft], { type: 'other/1' })).toMatchObject({ type: { key: 'other' }, versions: [] });
  });

  it('reads only a version’s id and a message type from the address', () => {
    const id = '0f0f0f0f-0000-4000-8000-000000000001';
    expect(matchSearch.parse({ type: 'test-item/1', mapping: id })).toEqual({ type: 'test-item/1', mapping: id });
    expect(matchSearch.parse({ type: '../x', mapping: 'm1' })).toEqual({ type: undefined, mapping: undefined });
  });
});

describe('codes', () => {
  it('needing an answer are the messages’ and the sample’s, one row a code whatever its case, the most held first', () => {
    const list = aList({
      entries: [
        anEntry({ theirValue: 'P7', timesHeld: 2 }),
        anEntry({ theirValue: 'P8', timesHeld: 5 }),
        anEntry({ theirValue: 'P1', disposition: 'MapTo', ourValue: 'urgent' }),
        anEntry({ theirValue: null, valueHidden: true }),
      ],
    });
    const rows = unansweredOf(list, [
      { listKey: list.listKey, theirValue: 'p7', items: 4 },
      { listKey: list.listKey, theirValue: 'P9', items: 1 },
      { listKey: list.listKey, theirValue: 'p1', items: 9 }, // answered since the sample was run
      { listKey: 'another', theirValue: 'P5', items: 1 },
    ]);
    expect(rows.map((r) => [r.theirValue, r.entry?.timesHeld ?? 0, r.inSample])).toEqual([
      ['P8', 5, 0],
      ['P7', 2, 4],
      ['P9', 0, 1],
    ]);
  });

  it('offer our codes and the answers that are none of them, and keep one no longer offered', () => {
    expect(choicesOf(aList()).map((c) => c.label)).toEqual([
      'No answer yet',
      'Routine',
      'Urgent',
      'Unknown, on purpose',
      'Not recorded, on purpose',
      'Skip messages with this code',
    ]);
    const left = anEntry({ disposition: 'MapTo', ourValue: 'u9', ourLabel: 'Officer Gone' });
    expect(choicesOf(aList(), left)).toContainEqual({ id: choiceOf(left), label: 'Officer Gone (no longer offered)' });
  });

  it('are sent as an answer of the server’s', () => {
    const row = { key: rowKey('kinds', 'P1'), listKey: 'kinds', theirValue: 'P1', expectedRevision: 3 };
    expect(answerRequest({ ...row, choice: 'code:urgent' })).toEqual({
      theirValue: 'P1',
      disposition: 'MapTo',
      ourValue: 'urgent',
      expectedRevision: 3,
    });
    expect(answerRequest({ ...row, choice: 'SkipMessage' })).toMatchObject({
      disposition: 'SkipMessage',
      ourValue: null,
    });
  });

  it('are added once', () => {
    const list = aList({ entries: [anEntry({ theirValue: 'P1' })] });
    expect(valueProblem(' p1 ', list)).toBe('This code is already on the list.');
    expect(valueProblem('  ', list)).toBe('Enter their code.');
    expect(valueProblem('P2', list)).toBeUndefined();
  });
});

it('says first what a test found wrong', () => {
  const found = (itemsWithProblems: number, itemsSkipped: number) =>
    headline(aPreview({ itemCount: 4, itemsWithProblems, itemsSkipped }));
  expect(found(1, 2)).toEqual({ kind: 'warning', title: '1 item of 4 would be held for a person' });
  expect(found(0, 4)).toEqual({ kind: 'warning', title: 'Every item would be skipped' });
  expect(found(0, 1)).toEqual({ kind: 'success', title: 'All 3 items are read in full, and 1 item skipped' });
});
