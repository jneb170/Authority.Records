// The agency's units as a tree (roadmap 1.3R, PR 2), from the flat list `GET /api/v1/units` gives: parents before
// children, siblings by name (GetOrgUnitsQuery). Inactive units stay in the tree, marked by the screen, because records and
// assignment history keep pointing at them. The server is the authority on every rule; these only keep the screen from
// offering what it would refuse (a unit under itself or a unit beneath it, a unit under an inactive one).
import type { OrgUnit } from './api';

export interface UnitNode {
  unit: OrgUnit;
  children: UnitNode[];
}

/**
 * The tree: each unit under its parent, in the list's order. A unit whose parent is not in the list (a list read without
 * inactive units, under an inactive parent) is shown at the top rather than lost.
 */
export function unitTree(units: readonly OrgUnit[]): UnitNode[] {
  const nodes = new Map(units.map((unit) => [unit.id, { unit, children: [] as UnitNode[] }]));
  const roots: UnitNode[] = [];
  for (const unit of units) {
    const node = nodes.get(unit.id);
    if (!node) continue;
    const parent = unit.parentId ? nodes.get(unit.parentId) : undefined;
    if (parent && parent !== node) parent.children.push(node);
    else roots.push(node);
  }
  return roots;
}

/** The unit and every unit beneath it, by the parent links (the server's materialised path, read from the list). */
export function subtreeIds(units: readonly OrgUnit[], unitId: string): Set<string> {
  const children = new Map<string, string[]>();
  for (const u of units) {
    if (!u.parentId) continue;
    const list = children.get(u.parentId) ?? [];
    list.push(u.id);
    children.set(u.parentId, list);
  }
  const found = new Set<string>();
  const pending = [unitId];
  while (pending.length) {
    const id = pending.pop() as string;
    if (found.has(id)) continue;
    found.add(id);
    pending.push(...(children.get(id) ?? []));
  }
  return found;
}

/** "Patrol › North district › Squad 2": the unit's names from the top down, for a choice that must say where it is. */
export function unitPath(units: readonly OrgUnit[], unitId: string): string {
  const byId = new Map(units.map((u) => [u.id, u]));
  const names: string[] = [];
  const seen = new Set<string>();
  for (let u = byId.get(unitId); u && !seen.has(u.id); u = u.parentId ? byId.get(u.parentId) : undefined) {
    seen.add(u.id);
    names.unshift(u.name);
  }
  return names.join(' › ');
}

/**
 * The units a unit may be placed under, in tree order: active ones (OrgUnit refuses an inactive parent), never the unit
 * or a unit beneath it (unit.cycle). Its current parent stays a choice even when inactive, so a unit's other details can be
 * saved where it is. With no unit (a new one), every active unit.
 */
export function parentChoices(units: readonly OrgUnit[], unit?: OrgUnit): OrgUnit[] {
  const excluded = unit ? subtreeIds(units, unit.id) : new Set<string>();
  return units.filter((u) => !excluded.has(u.id) && (u.isActive || u.id === unit?.parentId));
}

/** The kinds of unit (OrgUnitKind): a division starts a division for division scope; a unit does not. */
export const UnitKind = { Unit: 0, Division: 1 } as const;

export function kindName(kind: number): string {
  return kind === UnitKind.Division ? 'Division' : 'Unit';
}

/** "Bureau (division)", "Squad", "Division": the agency's word for the unit when it has one, and whether it is a division. */
export function describeUnit(unit: Pick<OrgUnit, 'kind' | 'typeLabel'>): string {
  const label = unit.typeLabel?.trim();
  if (!label) return kindName(unit.kind);
  return unit.kind === UnitKind.Division ? `${label} (division)` : label;
}
