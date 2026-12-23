// Which fields a kind takes and what is sent: a field of another kind is a 400, so it is never in the body, whatever was typed before.
import { checkTerms, ownerNoticesFor, termsBody, termsFields } from './dispositionTerms';
import type { DispositionKind } from './labels';
import { dispositionKindLabels } from './labels';

const values = (v: Record<string, string>) => (name: string) => v[name] ?? '';
const law = { stateTerms: true, register: false };

describe('termsFields', () => {
  it('asks for an order only where one can be the basis, and for the law’s fields only where the state asks', () => {
    const kinds = Object.keys(dispositionKindLabels) as DispositionKind[];
    expect(kinds.filter((k) => !termsFields(k, values({}), law).has('orderCourt'))).toEqual([
      'KeptByParty',
      'WriteOff',
      'Retain',
    ]);
    expect([...termsFields('Sale', values({}), { stateTerms: false, register: false })]).toEqual([
      'reason',
      'orderCourt',
      'orderNumber',
    ]);
    // The register is named only to who may read it.
    expect(termsFields('Destroy', values({ order: 'o1' }), law).has('directs')).toBe(false);
    expect(termsFields('Destroy', values({ order: 'o1' }), { stateTerms: true, register: true }).has('directs')).toBe(
      true,
    );
  });

  it('sends nothing typed for another kind or ground', () => {
    const typed = values({
      reason: ' The case is over ',
      method: 'Incineration',
      party: 'Lab',
      ground: 'SentenceServed',
      defendantOn: '2026-01-02',
      retentionOn: '2026-01-03',
      value: '12',
    });
    const body = termsBody(termsFields('Destroy', typed, law), typed);
    expect(body).toMatchObject({ reason: 'The case is over', destructionMethodCode: 'Incineration', partyCode: null });
    expect(body.state).toMatchObject({
      ground: 'SentenceServed',
      defendantNoticeProvedOn: '2026-01-02',
      retentionNoticeOn: null,
      fairMarketValue: null,
    });
    // With nothing of the law filled in there is no such part at all.
    expect(termsBody(termsFields('Destroy', values({}), law), values({})).state).toBeNull();
  });
});

describe('checkTerms', () => {
  const check = (kind: DispositionKind, v: Record<string, string>) =>
    checkTerms(kind, termsFields(kind, values(v), law), values(v), '2026-12-23');

  it('needs the order’s court and number together', () => {
    expect(check('Sale', { reason: 'Nobody claimed it', orderCourt: '296th' })).toEqual({
      orderNumber: 'Give the order’s number.',
    });
    expect(check('Sale', { reason: 'Nobody claimed it', orderNumber: '12' })).toHaveProperty('orderCourt');
  });

  it('takes a review day only after today, or none', () => {
    expect(check('Retain', { reason: 'An appeal is due' })).toEqual({});
    expect(check('Retain', { reason: 'An appeal is due', reviewOn: '2026-12-23' })).toHaveProperty('reviewOn');
  });

  it('needs the three notices of a sentence served', () => {
    const found = check('Destroy', { reason: 'The case is over', method: 'x', ground: 'SentenceServed' });
    expect(Object.keys(found).sort()).toEqual(['attorneyOn', 'courtOn', 'defendantOn']);
  });
});

it('offers for each kind only the notices the server takes with it', () => {
  expect(ownerNoticesFor('Destroy')).not.toContain('OwnerUnknownLowValue');
  expect(ownerNoticesFor('DeliverForDisposition')).toEqual(['AtRelease']);
  expect(ownerNoticesFor('Retain')).toEqual([]);
});
