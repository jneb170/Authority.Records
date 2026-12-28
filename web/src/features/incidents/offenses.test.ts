import type { Charge, RecordCharge } from './api';
import {
  isOnReport,
  noStagedCharges,
  occurredOnDate,
  offenseRows,
  stageAdd,
  stageRemove,
  toChargeChanges,
  unstageRemove,
} from './offenses';

const linked = [{ chargeId: 'a', offenseName: 'Assault', isActive: true } as RecordCharge];
const theft = {
  id: 't',
  offenseName: 'Theft',
  isActive: true,
  effectiveFrom: '2025-09-01',
  effectiveTo: null,
} as Charge;

describe('offenses staged for the save', () => {
  it('adds a charge once, and not one already linked', () => {
    let s = stageAdd(noStagedCharges, theft, linked);
    s = stageAdd(s, theft, linked);
    s = stageAdd(s, { ...theft, id: 'a' }, linked);
    expect(toChargeChanges(s)).toEqual({ add: ['t'], remove: [] });
  });

  it('lists a charge once when the report is read back before the staged one is let go', () => {
    const s = stageAdd(noStagedCharges, theft, linked);
    const saved = [...linked, { chargeId: 't', offenseName: 'Theft', isActive: true } as RecordCharge];
    expect(offenseRows(saved, s).map((r) => [r.chargeId, r.state])).toEqual([
      ['a', 'linked'],
      ['t', 'linked'],
    ]);
    // One press removes it: the row on screen is the linked one.
    expect(toChargeChanges(stageRemove(s, 't', saved))).toEqual({ add: [], remove: ['t'] });
  });

  it('removes a linked charge on the save, and drops a staged one at once', () => {
    let s = stageAdd(noStagedCharges, theft, linked);
    s = stageRemove(s, 't');
    s = stageRemove(s, 'a');
    expect(toChargeChanges(s)).toEqual({ add: [], remove: ['a'] });
    expect(isOnReport('a', linked, s)).toBe(false);
    expect(offenseRows(linked, s).map((r) => r.state)).toEqual(['removing']);
  });

  it('keeps a linked charge when it is added back or the removal is undone', () => {
    const removed = stageRemove(noStagedCharges, 'a');
    expect(toChargeChanges(stageAdd(removed, { ...theft, id: 'a' }, linked))).toEqual({ add: [], remove: [] });
    expect(toChargeChanges(unstageRemove(removed, 'a'))).toEqual({ add: [], remove: [] });
  });

  it('takes the date from the occurred-on field, which is already in the report zone', () => {
    expect(occurredOnDate('2026-11-26T23:30')).toBe('2026-11-26');
    expect(occurredOnDate('')).toBeUndefined();
  });

  it("shows the server's statute label, so a generic charge says no statute, on a linked and a staged row", () => {
    const generic = {
      chargeId: 'g',
      offenseName: 'THEFT CLASS C',
      statuteLabel: 'no statute',
      statuteCitation: 'CLASS C',
    } as RecordCharge;
    const cited = {
      chargeId: 'c',
      offenseName: 'Robbery',
      statuteLabel: 'PC 29.02',
      statuteCitation: '29.02',
    } as RecordCharge;
    const staged = stageAdd(
      noStagedCharges,
      { ...theft, statuteLabel: 'no statute', statuteCitation: 'CLASS C' } as Charge,
      [],
    );
    expect(offenseRows([generic, cited], staged).map((r) => r.statuteCitation)).toEqual([
      'no statute',
      'PC 29.02',
      'no statute',
    ]);
  });
});
