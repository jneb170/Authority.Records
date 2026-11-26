import { describe, expect, it } from 'vitest';
import {
  hasLinkChanges,
  noLinks,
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
      primaryIncidentId: 'p',
      incidentIdsToAdd: ['b'],
      incidentIdsToRemove: ['a'],
      primaryConflicts: ['p'],
    });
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
