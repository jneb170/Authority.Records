import { describe, expect, it } from 'vitest';
import { childrenOf, fieldsOf, mergeFields, moveTargets, subtreeOf } from './locationTree';
import { locations } from './testEvidence';

const [main, drop, gen] = locations as [(typeof locations)[0], (typeof locations)[0], (typeof locations)[0]];
const bin = { ...gen, id: 'loc-bin', code: 'BIN', name: 'Bin 1', depth: 2, parentId: 'loc-gen' };
const annex = { ...main, id: 'loc-annex', code: 'ANNEX', name: 'Annex' };
const all = [main, drop, gen, bin, annex];
const ids = (list: { id: string }[]) => list.map((l) => l.id);

describe('the location tree', () => {
  it('knows what is beneath a location, and its level', () => {
    expect(ids(subtreeOf('loc-main', all))).toEqual(['loc-main', 'loc-drop', 'loc-gen', 'loc-bin']);
    expect(ids(childrenOf(null, all))).toEqual(['loc-main', 'loc-annex']);
    // A child whose parent is not in the list (no longer in use) still shows, at the top.
    expect(ids(childrenOf(null, [bin, annex]))).toEqual(['loc-bin', 'loc-annex']);
  });

  it('moves a location under any other in use but itself, what is beneath it and where it is, within six levels', () => {
    expect(ids(moveTargets(gen, all))).toEqual(['loc-drop', 'loc-annex']);
    expect(ids(moveTargets(gen, [main, drop, gen, bin, { ...annex, isActive: false }]))).toEqual(['loc-drop']);
    // General shelving has a bin beneath it: under a location at the fifth level the bin would be at the seventh.
    const deep = { ...annex, id: 'loc-deep', depth: 4 };
    expect(ids(moveTargets(gen, [...all, deep]))).not.toContain('loc-deep');
    expect(ids(moveTargets(bin, [...all, deep]))).toContain('loc-deep');
  });

  it('keeps what was typed after someone else’s change, and takes theirs where nothing was', () => {
    const before = fieldsOf(gen);
    const typed = { ...before, name: 'Shelving, east' };
    const saved = fieldsOf({ ...gen, name: 'Shelving', sortOrder: 5 });
    expect(mergeFields(typed, before, saved)).toEqual({ ...before, name: 'Shelving, east', order: '5' });
  });
});
