import type { Charge } from '../../api/lookups';
import { describe, expect, it } from 'vitest';
import {
  hasLinkChanges,
  noLinks,
  chargeOnArrest,
  stageChargeAdd,
  stageChargeRemove,
  undoChargeRemove,
  reconcileLinks,
  stageAdd,
  stagePrimary,
  stageRemove,
  undoRemove,
  type IncidentRef,
} from './links';

const inc = (id: string): IncidentRef => ({ id, recordNumber: 100, incidentNum: `26-${id}` });

describe('staged links', () => {
  it('adds an incident once, and undoes a staged removal instead of adding it again', () => {
    let s = stageAdd(noLinks, inc('b'), ['a']);
    s = stageAdd(s, inc('b'), ['a']);
    expect(s.addIncidents.map((i) => i.id)).toEqual(['b']);
    expect(stageAdd(noLinks, inc('a'), ['a'])).toBe(noLinks);
    const removed = stageRemove(noLinks, 'a');
    expect(stageAdd(removed, inc('a'), ['a']).removeIncidentIds).toEqual([]);
    expect(hasLinkChanges(noLinks)).toBe(false);
    expect(hasLinkChanges(s)).toBe(true);
  });

  it('no longer counts an add or remove that someone else made meanwhile', () => {
    const s = stageRemove(stageAdd(noLinks, inc('b'), ['a']), 'a');
    expect(hasLinkChanges(s, ['a'])).toBe(true);
    // Meanwhile b was linked and a unlinked by another user.
    expect(hasLinkChanges(s, ['b'])).toBe(false);
  });

  it('unlinks a staged link someone else made meanwhile, and only drops one not linked', () => {
    const staged = stageAdd(noLinks, inc('b'), []);
    expect(stageRemove(staged, 'b', ['b']).removeIncidentIds).toEqual(['b']);
    expect(stageRemove(staged, 'b', ['b']).addIncidents).toEqual([]);
    expect(stageRemove(staged, 'b', [])).toMatchObject({ addIncidents: [], removeIncidentIds: [] });
    // Unlinking it twice marks it once.
    expect(stageRemove(stageRemove(staged, 'b', ['b']), 'b', ['b']).removeIncidentIds).toEqual(['b']);
  });

  it('drops a staged add on remove, and undoes a removal', () => {
    const s = stageRemove(stageAdd(noLinks, inc('b'), []), 'b');
    expect(s.addIncidents).toEqual([]);
    expect(s.removeIncidentIds).toEqual([]);
    expect(undoRemove(stageRemove(noLinks, 'a'), 'a').removeIncidentIds).toEqual([]);
  });

  it('makes another incident primary, and undoes it by choosing the stored primary again', () => {
    const s = stagePrimary(stageRemove(noLinks, 'b'), 'b', 'a');
    expect(s.primaryIncidentId).toBe('b');
    expect(s.removeIncidentIds).toEqual([]);
    expect(stagePrimary(s, 'a', 'a').primaryIncidentId).toBeUndefined();
  });

  it('reconciles with the newest read: no double add, no stale remove, never the primary', () => {
    const s = { ...noLinks, addIncidents: [inc('b'), inc('c')], removeIncidentIds: ['a', 'd', 'p'] };
    // Meanwhile another user linked c, unlinked d, and made p the primary.
    const r = reconcileLinks(s, { nameId: 'n1', primaryIncidentId: 'p' }, ['a', 'c', 'p']);
    expect(r).toEqual({
      nameId: 'n1',
      refreshSnapshot: false,
      primaryIncidentId: 'p',
      incidentIdsToAdd: ['b'],
      incidentIdsToRemove: ['a'],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
      primaryConflicts: ['p'],
    });
  });

  it('counts a staged copy from the name record as a change, and drops it under another arrestee', () => {
    const s = { ...noLinks, refreshSnapshot: true };
    expect(hasLinkChanges(s, [], { nameId: 'n1' })).toBe(true);
    expect(reconcileLinks(s, { nameId: 'n1' }, []).refreshSnapshot).toBe(true);
    const other = { ...s, arrestee: { id: 'n2', label: 'Other' } };
    expect(reconcileLinks(other, { nameId: 'n1' }, [])).toMatchObject({ nameId: 'n2', refreshSnapshot: false });
  });

  it('stages charges: an add, a remove kept by choosing it again, a staged add dropped by removing it', () => {
    const charge = (id: string, from?: string, to?: string) =>
      ({ id, offenseName: id, effectiveFrom: from, effectiveTo: to }) as unknown as Charge;
    let s = stageChargeAdd(noLinks, charge('c2'), ['c1']);
    expect(s.addCharges.map((c) => c.id)).toEqual(['c2']);
    expect(stageChargeAdd(s, charge('c1'), ['c1'])).toBe(s);
    expect(chargeOnArrest('c1', ['c1'], s)).toBe(true);
    s = stageChargeRemove(s, 'c1');
    expect(chargeOnArrest('c1', ['c1'], s)).toBe(false);
    expect(hasLinkChanges(s, [], undefined, ['c1'])).toBe(true);
    expect(stageChargeAdd(s, charge('c1'), ['c1']).removeChargeIds).toEqual([]);
    expect(undoChargeRemove(s, 'c1').removeChargeIds).toEqual([]);
    s = stageChargeRemove(s, 'c2');
    expect(s.addCharges).toEqual([]);
    expect(reconcileLinks(s, { nameId: 'n1' }, [])).toMatchObject({ chargeIdsToAdd: [], chargeIdsToRemove: ['c1'] });
    // Someone else unlinked it meanwhile: nothing left to change.
    expect(hasLinkChanges(s, [], undefined, [])).toBe(false);
  });

  it('keeps a staged charge on the arrest when someone else changed its link meanwhile', () => {
    const charge = { id: 'c1', offenseName: 'c1' } as unknown as Charge;
    // Staged for removal, then unlinked by someone else: choosing it again adds it.
    const removed = stageChargeRemove(noLinks, 'c1');
    expect(stageChargeAdd(removed, charge, [])).toMatchObject({ addCharges: [charge], removeChargeIds: [] });
    // Staged to add, then linked by someone else: removing the row unlinks it.
    const added = stageChargeAdd(noLinks, charge, []);
    expect(stageChargeRemove(added, 'c1', ['c1'])).toMatchObject({ addCharges: [], removeChargeIds: ['c1'] });
    expect(stageChargeRemove(added, 'c1', [])).toMatchObject({ addCharges: [], removeChargeIds: [] });
  });

  it('sends the chosen arrestee and the staged primary', () => {
    const s = { ...noLinks, arrestee: { id: 'n2', label: 'Roe, Rick' }, primaryIncidentId: 'b' };
    const r = reconcileLinks(stageAdd(s, inc('b'), ['a']), { nameId: 'n1', primaryIncidentId: 'a' }, ['a']);
    expect(r).toMatchObject({ nameId: 'n2', primaryIncidentId: 'b', incidentIdsToAdd: ['b'] });
  });

  it('does not count what another user has already done as a change', () => {
    const latest = { nameId: 'n2', primaryIncidentId: 'b' };
    expect(hasLinkChanges({ ...noLinks, arrestee: { id: 'n2', label: 'Roe' } }, [], latest)).toBe(false);
    expect(hasLinkChanges({ ...noLinks, primaryIncidentId: 'b' }, ['b'], latest)).toBe(false);
    expect(hasLinkChanges({ ...noLinks, primaryIncidentId: 'c' }, ['b'], latest)).toBe(true);
  });
});
