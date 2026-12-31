// What the roles screens work out for themselves (roadmap 1.3R PR 6): the grants as edited over those saved, how they differ
// from the role's default (R8), which of them the editor could not give back (R19), and what a copy leaves out (R3). Everything
// about what a change does or may do is the server's: the preview, the refusals and the confirmation.
import type { AgencyRole, PermissionEntry, PermissionHolders, RoleGrant, RolePreview } from './api';

/** A role's grants: each permission it holds, with the scope. */
export type Grants = Readonly<Record<string, string>>;
/** What the editor changed and has not saved: a permission's new scope, or null where it was taken away. */
export type GrantChanges = Readonly<Record<string, string | null>>;

/** PermissionScope's names, narrowest first; each reaches everything the ones before it do. */
export const scopeOrder = ['own', 'assigned', 'unit', 'division', 'agency'] as const;

/** RoleNames.Admin, the one role that is never retired (R5). */
export const adminRole = 'Admin';

/** A role the agency made; any other is one of the default roles. */
export const isCustom = (role: Pick<AgencyRole, 'kind'>) => role.kind === 'Custom';
/** A default role, or a role the agency made from one; a role made empty has none to compare it with. */
export const hasDefault = (role: AgencyRole) => !isCustom(role) || role.basedOn !== null;

const scopeNames: Record<string, string> = {
  own: 'Their own records',
  assigned: 'Records assigned to them',
  unit: 'Their unit’s records',
  division: 'Their division’s records',
  agency: 'The whole agency',
};
/** A scope for a picklist or a mark. What it reaches for one permission is said by the preview, in the server's words. */
export const scopeName = (scope: string) => scopeNames[scope] ?? scope;

const rank = (scope: string) => scopeOrder.indexOf(scope as (typeof scopeOrder)[number]);
/** Whether `scope` reaches at least as far as `other`. */
export const covers = (scope: string, other: string) => rank(scope) >= rank(other);

export const grantsOf = (grants: readonly RoleGrant[]): Grants =>
  Object.fromEntries(grants.map((g) => [g.permission, g.scope]));

export const toGrantList = (grants: Grants): RoleGrant[] =>
  Object.entries(grants)
    .map(([permission, scope]) => ({ permission, scope }))
    .sort((a, b) => (a.permission < b.permission ? -1 : 1));

/** The grants a save would send: those saved, with the changes made. */
export function edited(saved: Grants, changes: GrantChanges): Grants {
  const now = new Map(Object.entries(saved));
  for (const [permission, scope] of Object.entries(changes)) {
    if (scope === null) now.delete(permission);
    else now.set(permission, scope);
  }
  return Object.fromEntries(now);
}

/** The changes with one more, or one fewer when it puts back what is saved. */
export function withChange(
  saved: Grants,
  changes: GrantChanges,
  permission: string,
  scope: string | null,
): GrantChanges {
  return stillChanging(saved, { ...changes, [permission]: scope });
}

/** The changes that still change something over `saved`: another save may have made some of them already. */
export const stillChanging = (saved: Grants, changes: GrantChanges): GrantChanges =>
  Object.fromEntries(Object.entries(changes).filter(([p, scope]) => (saved[p] ?? null) !== scope));

/**
 * The changes begun on `saved`, over the `newest` save, somebody else's. A permission both changed keeps what they made of it, and
 * is in `overruled`: a reach narrowed here would otherwise give back a permission they took away.
 */
export function changesOver(saved: Grants, newest: Grants, changes: GrantChanges) {
  const still = Object.entries(stillChanging(newest, changes));
  const theirs = ([permission]: [string, unknown]) => saved[permission] !== newest[permission];
  return {
    changes: Object.fromEntries(still.filter((c) => !theirs(c))) as GrantChanges,
    overruled: still.filter(theirs).map(([permission]) => permission),
  };
}

/**
 * The scope a permission takes when it is ticked: the one it was saved at, else the one the role's default holds it at (the
 * default role set holds some narrower than the agency), else the whole agency.
 */
export const scopeWhenGiven = (role: AgencyRole, permission: string): string =>
  grantsOf(role.grants)[permission] ?? grantsOf(role.defaultGrants)[permission] ?? 'agency';

export interface Difference {
  permission: string;
  /** The scope before; null where it was not held. */
  from: string | null;
  /** The scope after; null where it is no longer held. */
  to: string | null;
}

/** What changes from one set of grants to another, in the catalogue's order. */
export function differences(catalog: readonly PermissionEntry[], from: Grants, to: Grants): Difference[] {
  return catalog
    .map(({ permission }) => ({ permission, from: from[permission] ?? null, to: to[permission] ?? null }))
    .filter((d) => d.from !== d.to);
}

/** The permissions of one module, in the catalogue's order. */
export interface PermissionGroup {
  module: string;
  name: string;
  entries: PermissionEntry[];
}

export function byModule(catalog: readonly PermissionEntry[]): PermissionGroup[] {
  const groups = new Map<string, PermissionGroup>();
  for (const entry of catalog) {
    const group = groups.get(entry.module);
    if (group) group.entries.push(entry);
    else groups.set(entry.module, { module: entry.module, name: entry.moduleName, entries: [entry] });
  }
  return [...groups.values()];
}

/** Whether the role can hold the permission at all: a few are one role's alone, and refused in any other (3.3 D18). */
export const canHold = (entry: PermissionEntry, role: string) => entry.heldOnlyBy === null || entry.heldOnlyBy === role;

/** What the permission needs and the grants don't hold (D34): nobody holds it without them, and a save is refused. */
export const missingNeeds = (entry: PermissionEntry, grants: Grants): string[] =>
  entry.requires.filter((p) => grants[p] === undefined);

/** Whether a role with these grants gives the permission at least at the scope, with what it needs. */
const gives = (entry: PermissionEntry, grants: Grants, scope: string) => {
  const held = grants[entry.permission];
  return held !== undefined && covers(held, scope) && missingNeeds(entry, grants).length === 0;
};

export interface Lost {
  permission: string;
  /** The scope the role held it at, which the editor could not give it again. */
  scope: string;
  /** The editor holds it at that scope now, through this very role alone, so the change takes it from them too. */
  throughThisRole: boolean;
  /** The narrower scope the editor holds it at once the change is saved; null where they don't hold it. */
  youHold: string | null;
}

/**
 * What a change takes from the role that the editor could not give back (R19, D37): taken away or narrowed, and not held by the
 * editor at that scope once it is saved. A permission they hold only through this very role is one of them. Only what the editor holds
 * for good counts (`heldForGood`, R13): a role they have until a date gives nothing back.
 */
export function cannotGiveBack(
  catalog: readonly PermissionEntry[],
  roles: readonly AgencyRole[],
  role: AgencyRole,
  after: Grants,
): Lost[] {
  const saved = grantsOf(role.grants);
  const held = roles.filter((r) => r.heldForGood && !r.isRetired);
  const now = held.map((r) => grantsOf(r.grants));
  const mine = held.map((r) => (r.name === role.name ? after : grantsOf(r.grants)));
  return catalog.flatMap((entry) => {
    const scope = saved[entry.permission];
    if (scope === undefined) return [];
    const kept = after[entry.permission];
    if (kept !== undefined && covers(kept, scope)) return [];
    if (mine.some((grants) => gives(entry, grants, scope))) return [];
    return [
      {
        permission: entry.permission,
        scope,
        throughThisRole: now.some((grants) => gives(entry, grants, scope)),
        youHold: scopeOrder.findLast((s) => mine.some((grants) => gives(entry, grants, s))) ?? null,
      },
    ];
  });
}

export interface Restorers {
  /** Who can give it back, by name, `me` left out. */
  names: string[];
  /** False when the reads did not hold everybody, so there may be more. */
  complete: boolean;
}

const all = (holders: PermissionHolders) => holders.users.items.length >= holders.users.totalCount;

/**
 * Who could give the role back a permission it loses: an active user who may edit roles and holds it at that scope, neither of
 * the two only through what this change takes away. `after` are the role's grants once saved.
 */
export function whoCanGiveBack(
  lost: Lost,
  holders: PermissionHolders,
  editors: PermissionHolders,
  role: string,
  after: Grants,
  me: string,
): Restorers {
  // Nobody gives a role what they hold only until a date (R13).
  const byOtherRole = (from: { role: string; scope: string; endsOn: string | null }[], permission: string, scope: string) =>
    from.some((r) => r.endsOn === null && (r.role === role ? covers(after[permission] ?? '', scope) : covers(r.scope, scope)));
  const holds = new Set(
    holders.users.items
      .filter(
        (u) =>
          u.isActive &&
          u.notInEffect !== 'requirement-missing' &&
          byOtherRole(u.fromRoles, lost.permission, lost.scope),
      )
      .map((u) => u.userId),
  );
  return {
    names: editors.users.items
      .filter(
        (u) =>
          u.isActive &&
          u.userId !== me &&
          // Whoever edits roles needs what that needs, too.
          u.notInEffect !== 'requirement-missing' &&
          holds.has(u.userId) &&
          byOtherRole(u.fromRoles, editors.permission, 'agency'),
      )
      .map((u) => u.displayName),
    complete: all(holders) && all(editors),
  };
}

/** A role not made yet: its key is none a permission is held by alone. */
const noRole = '';

export interface CopyWithout {
  grants: Grants;
  /** Left out: the editor doesn't hold them, no other role can, or they need one that is left out. */
  left: string[];
  /** Given narrower than the role copied holds them: the scope the editor holds them at. */
  narrowed: string[];
}

/**
 * A copy without what the editor may not give (R3): each permission they don't hold, or one role alone can hold, left out, and
 * each they hold at a narrower scope given at theirs; then whatever needs one that was left out, since a role holds a permission only with what it needs (D34).
 */
export function copyWithout(
  catalog: readonly PermissionEntry[],
  source: Grants,
  cannotGrant: RolePreview['cannotGrant'],
): CopyWithout {
  let grants = edited(source, Object.fromEntries(catalog.filter((e) => !canHold(e, noRole)).map((e) => [e.permission, null])));
  for (const { permission, youHold } of cannotGrant) {
    const allowed = catalog.find((e) => e.permission === permission)?.scopes ?? [];
    if (grants[permission] === undefined) continue;
    grants = edited(grants, { [permission]: youHold != null && allowed.includes(youHold) ? youHold : null });
  }
  for (;;) {
    const without = catalog.filter((e) => grants[e.permission] !== undefined && missingNeeds(e, grants).length > 0);
    if (without.length === 0) break;
    grants = edited(grants, Object.fromEntries(without.map((e) => [e.permission, null])));
  }
  const changed = differences(catalog, source, grants);
  return {
    grants,
    left: changed.filter((d) => d.to === null).map((d) => d.permission),
    narrowed: changed.filter((d) => d.to !== null).map((d) => d.permission),
  };
}

/** AgencyRoleNames: a name is 2 to 60 characters once trimmed, a description up to 400. */
export const roleLimits = { nameMin: 2, name: 60, description: 400 } as const;

/** What the form can tell of a name without the server, which decides the rest (another role's name, a character it refuses). */
export function nameError(name: string, mayBeBlank: boolean): string | undefined {
  const length = name.trim().length;
  if (length === 0) return mayBeBlank ? undefined : 'Enter a name.';
  if (length < roleLimits.nameMin) return `Must be ${roleLimits.nameMin} characters or more.`;
  return length > roleLimits.name ? `Must be ${roleLimits.name} characters or fewer.` : undefined;
}

export const descriptionError = (description: string): string | undefined =>
  description.trim().length > roleLimits.description
    ? `Must be ${roleLimits.description} characters or fewer.`
    : undefined;

/** The pending permission with every other pending one it needs, which the server accepts only together. */
export function withPendingNeeds(pending: AgencyRole['pending'], permission: string): string[] {
  const found = [permission];
  for (const next of found) // grows while it is walked
    for (const need of pending.find((p) => p.permission === next)?.needs ?? [])
      if (!found.includes(need) && pending.some((p) => p.permission === need)) found.push(need);
  return found;
}
