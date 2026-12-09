// The tree from the flat list GET /units gives, and the parents a unit may be placed under.
import type { OrgUnit } from './api';
import { describeUnit, parentChoices, subtreeIds, unitPath, unitTree, type UnitNode } from './unitTree';

const unit = (id: string, parentId: string | null, over: Partial<OrgUnit> = {}): OrgUnit => ({
  id,
  parentId,
  name: id,
  code: null,
  kind: 0,
  typeLabel: null,
  isActive: true,
  depth: 0,
  version: 1,
  defaultRestriction: null,
  ...over,
});

// Patrol (a division) with North and South beneath it, Squad 2 under North; Investigations beside it; Old, inactive.
const units = [
  unit('Investigations', null),
  unit('Old', null, { isActive: false }),
  unit('Patrol', null, { kind: 1 }),
  unit('North', 'Patrol'),
  unit('Squad 2', 'North'),
  unit('South', 'Patrol'),
];

const shape = (nodes: UnitNode[]): unknown[] =>
  nodes.map((n) => (n.children.length ? { [n.unit.id]: shape(n.children) } : n.unit.id));

describe('unitTree', () => {
  it('puts each unit under its parent, in the order the server gives (parents first, siblings by name)', () => {
    expect(shape(unitTree(units))).toEqual(['Investigations', 'Old', { Patrol: [{ North: ['Squad 2'] }, 'South'] }]);
  });

  it('keeps inactive units in the tree', () => {
    expect(unitTree(units).map((n) => n.unit.id)).toContain('Old');
  });

  it('shows a unit whose parent is not in the list at the top rather than losing it', () => {
    expect(shape(unitTree([unit('Orphan', 'Gone'), unit('Top', null)]))).toEqual(['Orphan', 'Top']);
  });
});

describe('subtreeIds and unitPath', () => {
  it('finds the unit and every unit beneath it', () => {
    expect([...subtreeIds(units, 'Patrol')].sort()).toEqual(['North', 'Patrol', 'South', 'Squad 2']);
    expect([...subtreeIds(units, 'Squad 2')]).toEqual(['Squad 2']);
  });

  it('names a unit from the top down', () => {
    expect(unitPath(units, 'Squad 2')).toBe('Patrol › North › Squad 2');
    expect(unitPath(units, 'Investigations')).toBe('Investigations');
  });
});

describe('parentChoices', () => {
  const ids = (list: OrgUnit[]) => list.map((u) => u.id);

  it('never offers the unit itself or a unit beneath it, nor an inactive unit', () => {
    const patrol = units.find((u) => u.id === 'Patrol') as OrgUnit;
    expect(ids(parentChoices(units, patrol))).toEqual(['Investigations']);
    const north = units.find((u) => u.id === 'North') as OrgUnit;
    expect(ids(parentChoices(units, north))).toEqual(['Investigations', 'Patrol', 'South']);
  });

  it('offers every active unit for a new one', () => {
    expect(ids(parentChoices(units))).toEqual(['Investigations', 'Patrol', 'North', 'Squad 2', 'South']);
  });

  it('keeps an inactive current parent, so a unit under it can be saved where it is', () => {
    const under = [...units, unit('Archive', 'Old', { isActive: false })];
    const archive = under.find((u) => u.id === 'Archive') as OrgUnit;
    expect(ids(parentChoices(under, archive))).toContain('Old');
    expect(ids(parentChoices(under, under.find((u) => u.id === 'North')))).not.toContain('Old');
  });
});

describe('describeUnit', () => {
  it("says the agency's word for the unit, and whether it is a division", () => {
    expect(describeUnit({ kind: 0, typeLabel: null })).toBe('Unit');
    expect(describeUnit({ kind: 1, typeLabel: ' ' })).toBe('Division');
    expect(describeUnit({ kind: 0, typeLabel: 'Squad' })).toBe('Squad');
    expect(describeUnit({ kind: 1, typeLabel: 'Bureau' })).toBe('Bureau (division)');
  });
});
