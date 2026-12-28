import { describe, expect, it } from 'vitest';
import { renamesOrganization } from './priorName';

describe('renamesOrganization (1.13 PR 5b, D6)', () => {
  const org = { nameType: 'Business', lastOrBusinessName: 'Quick Stop' };
  it('is the new name when an organization that stays one is renamed in this edit', () => {
    expect(renamesOrganization(org, { nameType: 'Business', lastOrBusinessName: ' Quick Stop Two ' }, true)).toBe(
      'Quick Stop Two',
    );
  });
  it('is nothing for the same name in another case, an untouched name, a person, or a change of kind', () => {
    expect(renamesOrganization(org, { nameType: 'Business', lastOrBusinessName: 'QUICK STOP ' }, true)).toBeUndefined();
    expect(renamesOrganization(org, { nameType: 'Business', lastOrBusinessName: 'Other' }, false)).toBeUndefined();
    expect(renamesOrganization(org, { nameType: 'Person', lastOrBusinessName: 'Other' }, true)).toBeUndefined();
    expect(
      renamesOrganization(
        { nameType: 'Person', lastOrBusinessName: 'Smith' },
        { nameType: 'Business', lastOrBusinessName: 'Other' },
        true,
      ),
    ).toBeUndefined();
    expect(renamesOrganization(org, { nameType: 'Business', lastOrBusinessName: '  ' }, true)).toBeUndefined();
  });
});
