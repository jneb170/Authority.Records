// The estimate form's conversions: dollars to whole cents, hours in quarters, minutes to seconds; what is refused before
// anything is sent; and what the form opens with. No amount is worked out here: the server does that.
import { describe, expect, it } from 'vitest';
import {
  amountText,
  dollars,
  feeSchema,
  feeServerField,
  feeValues,
  money,
  newLine,
  readAmount,
  toCents,
  toFeeBody,
} from './feeForm';
import { testStatement } from './testRelease';

describe('money', () => {
  it.each([
    ['12', 1200],
    ['12.5', 1250],
    ['$1,200.05', 120005],
    ['.10', 10],
    ['0.29', 29], // 0.29 * 100 is 28.999999999999996
    ['0', 0],
    ['1000000', 100_000_000],
  ])('reads %s as %i cents', (text, cents) => {
    expect(toCents(text)).toBe(cents);
  });

  it.each(['', '.', 'ten', '1.234', '-5', '12,00', '1 2', '1000000.01'])('does not take %s for an amount', (text) => {
    expect(toCents(text)).toBeUndefined();
  });

  it('is written with its sign before the dollar', () => {
    expect([money(123450), money(-1000), money(0), dollars(123450)]).toEqual([
      '$1,234.50',
      '-$10.00',
      '$0.00',
      '1234.50',
    ]);
  });
});

describe("a line's amount", () => {
  it.each([
    ['StandardPage', '1,100', { quantity: 1100 }],
    ['Labor', '1.25', { quantity: 5 }],
    ['Programming', '.5', { quantity: 2 }],
    ['Mainframe', '1.5', { quantity: 90 }],
    ['Postage', '4.50', { quantity: 0, costCents: 450 }],
  ])('%s: %s', (kind, text, sent) => {
    expect(readAmount(kind, text)).toEqual(sent);
  });

  it.each([
    ['StandardPage', '1.5', 'Give a whole number.'],
    ['StandardPage', '0', 'Give how many, above none.'],
    ['Labor', '1.1', 'Give hours in quarters, such as 1.25.'],
    ['Labor', 'an hour', 'Give the time, above none.'],
    ['Postage', '0', 'Give dollars and cents, such as 4.50.'],
    ['StandardPage', '1000001', 'That is more than a statement holds.'],
  ])('%s: %s is refused', (kind, text, error) => {
    expect(readAmount(kind, text)).toEqual({ error });
  });

  it.each([
    ['Labor', 5, 0, '1.25'],
    ['Mainframe', 1, 0, '0.017'], // one second, which reads back as one
    ['Mainframe', 59, 0, '0.983'],
    ['Postage', 0, 450, '4.50'],
  ])('%s goes back into the form as it was', (kind, quantity, amountCents, text) => {
    expect(amountText({ kind, quantity, amountCents })).toBe(text);
    expect(readAmount(kind, text)).toMatchObject(kind === 'Postage' ? { costCents: amountCents } : { quantity });
  });
});

describe('the form', () => {
  const messages = (v: unknown) => feeSchema.safeParse(v).error?.issues.map((i) => [i.path.join('.'), i.message]) ?? [];

  it('opens with the two lines nearly every request has, and leaves out the one nobody filled in', () => {
    const v = feeValues(undefined);
    expect(v.lines.map((l) => l.kind)).toEqual(['StandardPage', 'Labor']);
    expect(messages(v)).toEqual([['lines.0.amount', 'Fill in at least one line.']]);
    const filled = { ...v, lines: v.lines.map((l, i) => (i === 0 ? { ...l, amount: '12' } : l)) };
    expect(messages(filled)).toEqual([]);
    expect(toFeeBody(filled).lines).toEqual([{ kind: 'StandardPage', quantity: 12 }]);
  });

  it("opens a final charge with the estimate's lines, without the overhead, which is worked out", () => {
    const v = feeValues(testStatement({ lessCostlyWay: 'Look at them here.' }));
    expect(v.lines).toEqual([
      { kind: 'StandardPage', amount: '1100', purpose: '', note: '' },
      { kind: 'Labor', amount: '1', purpose: 'LocateAndCopy', note: '' },
    ]);
    expect(toFeeBody(v)).toMatchObject({ lessCostlyWay: 'Look at them here.', combinedRequestIds: [] });
  });

  it('asks for the law behind a charge another law sets', () => {
    const v = { ...feeValues(undefined), lines: [{ ...newLine('OtherLaw'), amount: '6' }] };
    expect(messages(v)).toEqual([['lines.0.note', 'Name the law that sets this charge.']]);
  });

  it("puts the server's words on the field they are about", () => {
    expect([
      feeServerField('Lines[2].Quantity'),
      feeServerField('Lines[0].CostCents'),
      feeServerField('LessCostlyWay'),
      feeServerField('Kind'),
    ]).toEqual(['lines.2.amount', 'lines.0.amount', 'lessCostlyWay', undefined]);
  });
});
