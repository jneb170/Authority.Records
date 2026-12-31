// What the roles screens work out for themselves (roadmap 1.3R PR 6): the edited grants, the differences to a default, what the
// editor could not give back and who could (R19), and what a copy leaves out (R3).
import type { AgencyRole, PermissionEntry, PermissionHolders } from './api';
import {
  byModule,
  cannotGiveBack,
  changesOver,
  copyWithout,
  descriptionError,
  differences,
  edited,
  grantsOf,
  hasDefault,
  missingNeeds,
  nameError,
  scopeWhenGiven,
  stillChanging,
  toGrantList,
  whoCanGiveBack,
  withChange,
  withPendingNeeds,
} from './roleEditor';
import { entry, holdersOf, person, role } from './roleTestData';

const write = entry('incident.write', { requires: ['incident.read'], scopes: ['own', 'unit', 'agency'] });
const catalog: PermissionEntry[] = [
  entry('incident.read', { scopes: ['own', 'unit', 'agency'] }),
  write,
  entry('incident.approve', { requires: ['incident.write'] }),
  entry('case.read', { module: 'cases', moduleName: 'Cases', scopes: ['assigned', 'agency'] }),
  entry('admin.roles', { module: 'administration', moduleName: 'Administration' }),
];

describe('the edited grants', () => {
  const saved = { 'incident.read': 'agency', 'incident.write': 'own' };

  it('are those saved with the changes made: given, given another reach, taken away', () => {
    expect(edited(saved, { 'incident.read': 'unit', 'incident.write': null, 'case.read': 'assigned' })).toEqual({
      'incident.read': 'unit',
      'case.read': 'assigned',
    });
    expect(edited(saved, {})).toEqual(saved);
  });

  it('keep no change that puts back what is saved', () => {
    const taken = withChange(saved, {}, 'incident.write', null);
    expect(taken).toEqual({ 'incident.write': null });
    expect(withChange(saved, taken, 'incident.write', 'own')).toEqual({});
    // Given and taken away again before a save.
    expect(withChange(saved, { 'case.read': 'agency' }, 'case.read', null)).toEqual({});
  });

  it('carry over to a newer version only what it does not have yet', () => {
    const changes = { 'incident.write': null, 'case.read': 'agency' } as const;
    expect(stillChanging({ 'incident.read': 'agency', 'case.read': 'agency' }, changes)).toEqual({});
    expect(stillChanging(saved, changes)).toEqual(changes);
  });

  it('give way where somebody else changed the same permission', () => {
    const begun = { 'incident.read': 'agency', 'incident.write': 'agency', 'case.read': 'agency' };
    const changes = { 'incident.write': 'unit', 'case.read': 'assigned', 'incident.approve': 'agency' };
    // They took incident.write away and narrowed case.read as this editor did.
    const newest = { 'incident.read': 'agency', 'case.read': 'assigned' };
    expect(changesOver(begun, newest, changes)).toEqual({
      changes: { 'incident.approve': 'agency' },
      overruled: ['incident.write'],
    });
  });

  it('are sent in one order, whatever order they were ticked in', () => {
    expect(toGrantList({ b: 'agency', a: 'own' })).toEqual([
      { permission: 'a', scope: 'own' },
      { permission: 'b', scope: 'agency' },
    ]);
  });
});

describe('a permission ticked', () => {
  const officer = role('Officer', {
    grants: { 'incident.write': 'unit' },
    defaults: { 'incident.write': 'own', 'case.read': 'assigned' },
  });

  it('takes the reach it was saved at, else the default’s, else the whole agency', () => {
    // Ticked back after being unticked: never wider than it was.
    expect(scopeWhenGiven(officer, 'incident.write')).toBe('unit');
    expect(scopeWhenGiven(officer, 'case.read')).toBe('assigned');
    expect(scopeWhenGiven(officer, 'incident.read')).toBe('agency');
  });

  it('is without what it needs until that is ticked too', () => {
    expect(missingNeeds(write, { 'incident.write': 'own' })).toEqual(['incident.read']);
    expect(missingNeeds(write, { 'incident.write': 'own', 'incident.read': 'own' })).toEqual([]);
  });
});

describe('the catalogue', () => {
  it('is shown by module in its own order', () => {
    expect(byModule(catalog).map((g) => [g.name, g.entries.length])).toEqual([
      ['Incidents', 3],
      ['Cases', 1],
      ['Administration', 1],
    ]);
  });

  it('orders what differs, with the reach before and after', () => {
    expect(
      differences(
        catalog,
        { 'case.read': 'agency', 'incident.read': 'agency', 'incident.write': 'own' },
        { 'incident.write': 'unit', 'incident.read': 'agency', 'admin.roles': 'agency' },
      ),
    ).toEqual([
      { permission: 'incident.write', from: 'own', to: 'unit' },
      { permission: 'case.read', from: 'agency', to: null },
      { permission: 'admin.roles', from: null, to: 'agency' },
    ]);
  });
});

describe('what the editor could not give back', () => {
  const admin = role('Admin', { grants: { 'admin.roles': 'agency', 'incident.read': 'agency' } });
  const officer = role('Officer', {
    grants: { 'incident.read': 'agency', 'incident.write': 'unit', 'incident.approve': 'agency' },
  });
  /** The roles as the server gives them to an editor who holds these for good. */
  const held = (roles: AgencyRole[], holds: string[]) => roles.map((r) => ({ ...r, heldForGood: holds.includes(r.name) }));
  const lost = (holds: string[], of: AgencyRole, after: Record<string, string>, roles = [admin, officer]) =>
    cannotGiveBack(catalog, held(roles, holds), of, after).map(({ permission, scope }) => ({ permission, scope }));

  it('says why: not held, held through this very role, or held less widely', () => {
    const all = [admin, officer, role('Own', { grants: { 'incident.read': 'agency', 'incident.write': 'own' } })];
    const why = (holds: string[], after: Record<string, string>) =>
      cannotGiveBack(catalog, held(all, holds), officer, { 'incident.approve': 'agency', ...after }).find((l) => l.permission === 'incident.write');
    expect(why(['Admin'], { 'incident.read': 'agency' })).toMatchObject({ throughThisRole: false, youHold: null });
    expect(why(['Own'], { 'incident.read': 'agency' })).toMatchObject({ throughThisRole: false, youHold: 'own' });
    expect(why(['Officer'], { 'incident.read': 'agency' })).toMatchObject({ throughThisRole: true, youHold: null });
    expect(why(['Officer', 'Own'], { 'incident.read': 'agency' })).toMatchObject({ throughThisRole: true, youHold: 'own' });
    // Narrowed in the role itself: that is what they hold afterwards.
    expect(why(['Officer'], { 'incident.read': 'agency', 'incident.write': 'own' })).toMatchObject({
      throughThisRole: true,
      youHold: 'own',
    });
  });

  it('is what it takes away and they do not hold', () => {
    // incident.read the administrator holds, so it is no loss; the other two they don't.
    expect(lost(['Admin'], officer, {})).toEqual([
      { permission: 'incident.write', scope: 'unit' },
      { permission: 'incident.approve', scope: 'agency' },
    ]);
  });

  it('is a reach made narrower too, but never one made wider or left alone', () => {
    const { 'incident.approve': approve, ...rest } = grantsOf(officer.grants);
    expect(approve).toBe('agency');
    expect(lost(['Admin'], officer, { ...rest, 'incident.approve': 'agency', 'incident.write': 'own' })).toEqual([
      { permission: 'incident.write', scope: 'unit' },
    ]);
    expect(lost(['Admin'], officer, { ...rest, 'incident.approve': 'agency', 'incident.write': 'agency' })).toEqual([]);
  });

  it('asks for the reach the role had, not only the permission', () => {
    const own = role('Own', { grants: { 'incident.read': 'agency', 'incident.write': 'own' } });
    expect(lost(['Own'], officer, { 'incident.read': 'agency', 'incident.approve': 'agency' }, [own, officer])).toEqual([
      { permission: 'incident.write', scope: 'unit' },
    ]);
  });

  it('is what they hold only through this very role', () => {
    expect(lost(['Officer'], officer, { 'incident.read': 'agency', 'incident.write': 'unit' })).toEqual([
      { permission: 'incident.approve', scope: 'agency' },
    ]);
  });

  it('counts no retired role of theirs, and no permission they hold without what it needs', () => {
    const retired = role('Clerk', { grants: grantsOf(officer.grants), isRetired: true });
    expect(lost(['Clerk'], officer, {}, [retired, officer])).toHaveLength(3);
    const bare = role('Bare', { grants: { 'incident.approve': 'agency' } });
    expect(
      lost(['Bare'], officer, { 'incident.read': 'agency', 'incident.write': 'unit' }, [bare, officer]),
    ).toHaveLength(1);
  });
});

describe('who could give it back', () => {
  const lost = { permission: 'incident.write', scope: 'unit', throughThisRole: false, youHold: null };
  const editors = holdersOf('admin.roles', [
    person('me', 'Me', { Admin: 'agency' }),
    person('a', 'Avery', { Admin: 'agency' }),
    person('b', 'Blake', { Admin: 'agency' }),
    person('c', 'Casey', { Officer: 'agency' }),
    person('d', 'Drew', { Admin: 'agency' }, { isActive: false }),
  ]);
  const who = (holders: PermissionHolders, after = {}, from = editors) =>
    whoCanGiveBack(lost, holders, from, 'Officer', after, 'me');

  it('is an active role editor who holds it as widely, by name, never the editor', () => {
    const holders = holdersOf('incident.write', [
      person('me', 'Me', { Records: 'agency' }),
      person('a', 'Avery', { Records: 'agency' }),
      // Holds it narrower than the role did.
      person('b', 'Blake', { Records: 'own' }),
      person('d', 'Drew', { Records: 'agency' }),
      // Holds it, and may not edit roles.
      person('e', 'Emery', { Records: 'agency' }),
    ]);
    expect(who(holders)).toEqual({ names: ['Avery'], complete: true });
  });

  it('is nobody who holds it, or edits roles, only through the role that loses it', () => {
    const through = holdersOf('incident.write', [
      person('a', 'Avery', { Officer: 'agency' }),
      person('c', 'Casey', { Records: 'agency' }),
    ]);
    expect(who(through).names).toEqual([]);
    // Casey's admin.roles comes from the role being changed, and stays where the change leaves it there.
    expect(who(through, { 'admin.roles': 'agency' }).names).toEqual(['Casey']);
  });

  it('is nobody who holds it, or edits roles, only until a date', () => {
    const until = (p: ReturnType<typeof person>) => ({
      ...p,
      fromRoles: p.fromRoles.map((r) => ({ ...r, startsOn: '2026-12-01', endsOn: '2026-12-31' })),
    });
    const [avery, blake] = [person('a', 'Avery', { Records: 'agency' }), person('b', 'Blake', { Records: 'agency' })];
    expect(who(holdersOf('incident.write', [until(avery), blake])).names).toEqual(['Blake']);
    const acting = holdersOf('admin.roles', [person('a', 'Avery', { Admin: 'agency' }), until(person('b', 'Blake', { Admin: 'agency' }))]);
    expect(who(holdersOf('incident.write', [avery, blake]), {}, acting).names).toEqual(['Avery']);
  });

  it('says when it did not see everybody', () => {
    const holders = holdersOf('incident.write', [], 240);
    expect(who(holders)).toEqual({ names: [], complete: false });
  });

  it('leaves out who may not edit roles, for want of what that needs', () => {
    const holders = holdersOf('incident.write', [person('a', 'Avery', { Records: 'agency' }), person('b', 'Blake', { Records: 'agency' })]);
    const some = holdersOf('admin.roles', [
      person('a', 'Avery', { Desk: 'agency' }, { inEffect: false, notInEffect: 'requirement-missing' }),
      person('b', 'Blake', { Admin: 'agency' }),
    ]);
    expect(who(holders, {}, some).names).toEqual(['Blake']);
  });

  it('leaves out who holds it without what it needs', () => {
    const holders = holdersOf('incident.write', [
      person('a', 'Avery', { Records: 'agency' }, { inEffect: false, notInEffect: 'requirement-missing' }),
      // A module switched off, or their unit left out of it, does not stop them giving it.
      person('b', 'Blake', { Records: 'agency' }, { inEffect: false, notInEffect: 'module-switched-off' }),
    ]);
    expect(who(holders).names).toEqual(['Blake']);
  });
});

describe('a copy without what the editor may not give', () => {
  const source = { 'incident.read': 'agency', 'incident.write': 'agency', 'incident.approve': 'agency', 'case.read': 'agency' };

  it('leaves out what they do not hold, and then what needs it', () => {
    const copy = copyWithout(catalog, source, [{ permission: 'incident.write', scope: 'agency', youHold: null }]);
    expect(copy.grants).toEqual({ 'incident.read': 'agency', 'case.read': 'agency' });
    expect(copy.left).toEqual(['incident.write', 'incident.approve']);
    expect(copy.narrowed).toEqual([]);
  });

  it('gives what they hold narrower at their own reach, where the permission takes it', () => {
    const copy = copyWithout(catalog, source, [
      { permission: 'case.read', scope: 'agency', youHold: 'assigned' },
      // A reach the permission does not take cannot be given.
      { permission: 'incident.approve', scope: 'agency', youHold: 'own' },
    ]);
    expect(copy.grants).toEqual({ 'incident.read': 'agency', 'incident.write': 'agency', 'case.read': 'assigned' });
    expect(copy.narrowed).toEqual(['case.read']);
    expect(copy.left).toEqual(['incident.approve']);
  });

  it('is the whole role where nothing is refused', () => {
    expect(copyWithout(catalog, source, [])).toEqual({ grants: source, left: [], narrowed: [] });
  });
});

describe('names, defaults and what is accepted together', () => {
  it('checks a name’s length, and allows none only where the standard one takes its place', () => {
    expect(nameError('  ', false)).toBe('Enter a name.');
    expect(nameError('  ', true)).toBeUndefined();
    expect(nameError(' A ', false)).toBe('Must be 2 characters or more.');
    expect(nameError('a'.repeat(61), true)).toBe('Must be 60 characters or fewer.');
    expect(nameError('a'.repeat(60), false)).toBeUndefined();
    expect(descriptionError('a'.repeat(401))).toBe('Must be 400 characters or fewer.');
    expect(descriptionError('a'.repeat(400))).toBeUndefined();
  });

  it('compares a custom role only where it was made from a default', () => {
    expect(hasDefault(role('Officer'))).toBe(true);
    expect(hasDefault(role('custom-aaaaaaaaaaaa', { kind: 'Custom', basedOn: 'Officer' }))).toBe(true);
    expect(hasDefault(role('custom-aaaaaaaaaaaa', { kind: 'Custom' }))).toBe(false);
  });

  it('accepts a permission with every pending one it needs, directly or through another', () => {
    const waiting = (permission: string, needs: string[]) => ({
      permission,
      scope: 'agency',
      needs,
      canAccept: true,
      withoutHolding: false,
      refusal: null,
    });
    const pending = [waiting('a', ['b']), waiting('b', ['c']), waiting('c', []), waiting('d', [])];
    expect(withPendingNeeds(pending, 'a')).toEqual(['a', 'b', 'c']);
    expect(withPendingNeeds(pending, 'd')).toEqual(['d']);
  });
});
