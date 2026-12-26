import { describe, expect, it } from 'vitest';
import type { ReportProperty } from './api';
import {
  calendarDate,
  dateIssues,
  emptyFacts,
  factsFormSchema,
  factsOf,
  factsServerField,
  formatValue,
  summaryOfFactsErrors,
  linkFormSchema,
  toFacts,
  toLinkRequest,
  type FactsFormValues,
} from './reportFacts';

const issues = (
  schema: {
    safeParse: (v: unknown) => { success: boolean; error?: { issues: { path: PropertyKey[]; message: string }[] } };
  },
  v: unknown,
) => {
  const r = schema.safeParse(v);
  return r.success ? {} : Object.fromEntries((r.error?.issues ?? []).map((i) => [i.path.join('.'), i.message]));
};

const recovered = (roleId: string) => roleId === 'role-recovered';

describe('the report’s facts', () => {
  it('takes a value or unknown, never both, and whole numbers in range', () => {
    expect(issues(factsFormSchema(true), { ...emptyFacts(), value: '900', isValueUnknown: true }).value).toMatch(
      /not both/,
    );
    expect(issues(factsFormSchema(true), { ...emptyFacts(), value: '12.50' }).value).toMatch(/whole dollars/);
    expect(issues(factsFormSchema(true), { ...emptyFacts(), value: '1,200' })).toEqual({});
    expect(issues(factsFormSchema(true), { ...emptyFacts(), quantity: '0' }).quantity).toMatch(/1 to 999,999/);
    expect(issues(factsFormSchema(true), { ...emptyFacts(), quantity: '1000000' }).quantity).toMatch(/1 to 999,999/);
  });

  it('checks drug lines only for drugs: a line left from another item never blocks a save it cannot show', () => {
    const incomplete = { drugTypeId: '', quantity: '0.1234', measurementId: '' };
    expect(issues(factsFormSchema(false), { ...emptyFacts(), drugLines: [incomplete] })).toEqual({});
    expect(Object.keys(issues(factsFormSchema(true), { ...emptyFacts(), drugLines: [incomplete] })).sort()).toEqual([
      'drugLines.0.drugTypeId',
      'drugLines.0.measurementId',
      'drugLines.0.quantity',
    ]);
  });

  it('needs a drug type and measurement on each line, and a positive quantity with three decimals at most', () => {
    const line = { drugTypeId: '', quantity: '0.6', measurementId: 'm' };
    expect(issues(factsFormSchema(true), { ...emptyFacts(), drugLines: [line] })['drugLines.0.drugTypeId']).toMatch(
      /drug type/,
    );
    expect(
      issues(factsFormSchema(true), { ...emptyFacts(), drugLines: [{ ...line, drugTypeId: 't', quantity: '0.1234' }] })[
        'drugLines.0.quantity'
      ],
    ).toMatch(/three decimals/);
    // Empty is allowed: "not reported" (XX) has no quantity, and the server checks which measurement it is.
    expect(
      issues(factsFormSchema(true), { ...emptyFacts(), drugLines: [{ ...line, drugTypeId: 't', quantity: '' }] }),
    ).toEqual({});
  });

  it('sends every fact, a value of unknown as null, and drug lines only for drugs (10)', () => {
    const v: FactsFormValues = {
      ...emptyFacts(),
      quantity: '2',
      value: '1,200',
      isValueUnknown: false,
      remarks: '  ',
      drugLines: [{ drugTypeId: 't', quantity: '0.6', measurementId: 'm' }],
    };
    expect(toFacts(v, '10')).toEqual({
      quantity: 2,
      value: 1200,
      isValueUnknown: false,
      valueSourceId: null,
      locationId: null,
      ownerNameId: null,
      ownerWithheld: false,
      remarks: null,
      drugLines: [{ drugTypeId: 't', quantity: 0.6, measurementId: 'm' }],
    });
    expect(toFacts(v, '07').drugLines).toEqual([]);
    expect(toFacts({ ...v, isValueUnknown: true }, '07').value).toBeNull();
  });

  it('reads an entry back into the form', () => {
    const entry = {
      quantity: null,
      value: 900,
      isValueUnknown: false,
      valueSourceId: 's',
      locationId: null,
      ownerNameId: 'n',
      remarks: 'From the receipt.',
      drugLines: [{ drugTypeId: 't', drugTypeCode: 'E', quantity: 0.6, measurementId: 'm', measurementCode: 'OZ' }],
    } as unknown as ReportProperty;
    expect(factsOf(entry)).toEqual({
      quantity: '',
      value: '900',
      isValueUnknown: false,
      valueSourceId: 's',
      locationId: null,
      ownerNameId: 'n',
      remarks: 'From the receipt.',
      drugLines: [{ drugTypeId: 't', quantity: '0.6', measurementId: 'm' }],
    });
  });

  it('puts a drug line’s server error on the drug lines, not on the quantity', () => {
    expect(factsServerField('Facts.DrugLines[0].Quantity')).toBe('drugLines');
    expect(factsServerField('Facts.Quantity')).toBe('quantity');
    expect(factsServerField('Facts.Value')).toBe('value');
    expect(factsServerField('RoleId')).toBe('roleId');
    expect(factsServerField('Something')).toBeUndefined();
  });
});

describe('the link', () => {
  const schema = linkFormSchema('2026-11-27', '2026-11-20', recovered, false);
  const base = { ...emptyFacts(), roleId: 'role-stolen', involvedOn: '' };

  it('needs a role, and the date for a recovery', () => {
    expect(issues(schema, { ...base, roleId: '' }).roleId).toMatch(/Choose the role/);
    expect(issues(schema, base)).toEqual({});
    expect(issues(schema, { ...base, roleId: 'role-recovered' }).involvedOn).toBe(
      'Enter the date the item was recovered.',
    );
  });

  it('checks drug lines only when the item chosen is drugs', () => {
    const v = { ...base, drugLines: [{ drugTypeId: '', quantity: '1', measurementId: 'm' }] };
    expect(issues(linkFormSchema('2026-11-27', '2026-11-20', recovered, true), v)['drugLines.0.drugTypeId']).toMatch(
      /drug type/,
    );
    expect(issues(schema, v)).toEqual({});
  });

  it('keeps the date between the incident and today', () => {
    expect(dateIssues('2026-11-28', 'r', '2026-11-27', '2026-11-20', recovered)).toEqual([
      'The date cannot be after today.',
    ]);
    expect(dateIssues('2026-11-19', 'r', '2026-11-27', '2026-11-20', recovered)).toEqual([
      'The date cannot be before the incident.',
    ]);
    expect(dateIssues('2026-11-20', 'r', '2026-11-27', '2026-11-20', recovered)).toEqual([]);
    expect(dateIssues('2026-01-01', 'r', '2026-11-27', undefined, recovered)).toEqual([]);
  });

  it('sends the item, the role, the date or null, and the facts', () => {
    expect(toLinkRequest('p1', { ...base, involvedOn: '2026-11-21', value: '50' }, '07')).toMatchObject({
      propertyItemId: 'p1',
      roleId: 'role-stolen',
      involvedOn: '2026-11-21',
      facts: { value: 50 },
    });
    expect(toLinkRequest('p1', base, '07').involvedOn).toBeNull();
  });
});

describe('display', () => {
  it('shows a calendar date and a value', () => {
    expect(calendarDate('2026-11-20T00:00:00')).toBe('2026-11-20');
    expect(calendarDate(null)).toBe('');
    expect(formatValue({ value: 31500, isValueUnknown: false })).toBe('$31,500');
    expect(formatValue({ value: null, isValueUnknown: true })).toBe('Unknown');
    expect(formatValue({ value: null, isValueUnknown: false })).toBeUndefined();
  });
});

describe('the error summary of the facts', () => {
  it('lists each drug line’s field by its path, labelled by the drug, beside the other fields', () => {
    const { errors, labels } = summaryOfFactsErrors({
      value: { message: 'Give a value or say it is unknown, not both.' },
      drugLines: [undefined, { drugTypeId: { message: 'Choose the drug type.' }, quantity: { message: 'Bad.' } }],
    });
    expect(errors).toEqual({
      value: { message: 'Give a value or say it is unknown, not both.' },
      'drugLines.1.drugTypeId': { message: 'Choose the drug type.' },
      'drugLines.1.quantity': { message: 'Bad.' },
    });
    expect(labels['drugLines.1.drugTypeId']).toBe('Drug 2: type');
    expect(labels['drugLines.1.quantity']).toBe('Drug 2: quantity');
    expect(labels.value).toBe('Total value (whole dollars)');
  });

  it('keeps the list’s own error (too many lines)', () => {
    expect(summaryOfFactsErrors({ drugLines: { message: 'At most 20 drug lines.' } }).errors).toEqual({
      drugLines: { message: 'At most 20 drug lines.' },
    });
    expect(summaryOfFactsErrors({ drugLines: { root: { message: 'At most 20 drug lines.' } } }).errors).toEqual({
      drugLines: { message: 'At most 20 drug lines.' },
    });
  });
});
