import type { Charge, RecordCharge } from './api';
import {
  inEffectOn,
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

  it('warns about a charge not in effect on the occurred-on date, and says nothing without dates', () => {
    expect(inEffectOn(theft, '2025-08-31')).toBe(false);
    expect(inEffectOn(theft, '2025-09-01')).toBe(true);
    expect(inEffectOn({ effectiveFrom: null, effectiveTo: '2024-12-31' }, '2025-01-01')).toBe(false);
    expect(inEffectOn(theft, undefined)).toBeUndefined();
    expect(inEffectOn({}, '2025-01-01')).toBeUndefined();
  });

  it('takes the date from the occurred-on field, which is already in the report zone', () => {
    expect(occurredOnDate('2026-11-26T23:30')).toBe('2026-11-26');
    expect(occurredOnDate('')).toBeUndefined();
  });
});
