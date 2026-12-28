import { arrestTypeHelp } from './arrestTypes';

describe("the arrest type's help", () => {
  it('says what each standard type is, by the agency’s own name for it, and nothing of a type the agency made', () => {
    const help = arrestTypeHelp([
      { value: 'Warrant', label: 'Our warrant' },
      { value: 'Custodial', label: 'Custodial' },
      { value: 'constructor', label: 'Odd' },
    ]);
    expect(help).toBe('How the arrest came about. Our warrant: an arrest on a warrant your agency holds.');
  });

  it('is no help at all where the agency has no standard type, or while the list is read', () => {
    expect(arrestTypeHelp([{ value: 'Custodial', label: 'Custodial' }])).toBeUndefined();
    expect(arrestTypeHelp(undefined)).toBeUndefined();
  });
});
