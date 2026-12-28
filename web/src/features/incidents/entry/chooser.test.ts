import { describe, expect, it } from 'vitest';
import type { EntryChoice } from './api';
import { listTypes, typeForKey } from './chooser';

const type = (name: string, group = 'Crime', hint = ''): EntryChoice => ({
  id: `id-${name}`,
  name,
  hint,
  group,
  pattern: 'Information',
  kind: null,
  openParts: [],
  charges: [],
  putsChargeOn: false,
  sentencesStartNarrative: true,
});

const twelve = [
  type('Theft', 'Crime', 'Shoplifting, taken from a yard or porch'),
  type('Vehicle burglary', 'Crime', 'Something taken from a car'),
  type('Assault or family violence'),
  type('Vandalism'),
  type('Burglary', 'Crime', 'Home, business or building'),
  type('Stolen vehicle'),
  type('Drugs or weapon found'),
  type('Fraud or identity theft'),
  type('Missing person or runaway', 'NoCrime'),
  type('Found property', 'NoCrime'),
  type('Welfare check', 'NoCrime'),
  type('Other information report', 'NoCrime'),
];

describe('the "What happened?" list', () => {
  it('shows the two groups in the agency’s order, and gives the first nine the keys 1 to 9', () => {
    const listed = listTypes(twelve);
    expect(listed.map((g) => g.label)).toEqual(['What happened?', 'No crime, but worth a report']);
    expect(listed[0]?.types.map((t) => `${t.key} ${t.type.name}`)).toEqual([
      '1 Theft',
      '2 Vehicle burglary',
      '3 Assault or family violence',
      '4 Vandalism',
      '5 Burglary',
      '6 Stolen vehicle',
      '7 Drugs or weapon found',
      '8 Fraud or identity theft',
    ]);
    expect(listed[1]?.types.map((t) => `${t.key ?? '-'} ${t.type.name}`)).toEqual([
      '9 Missing person or runaway',
      '- Found property',
      '- Welfare check',
      '- Other information report',
    ]);
  });

  it('puts the first group first even where the server sends a type of the second ahead of it', () => {
    const listed = listTypes([type('Welfare check', 'NoCrime'), type('Theft')]);
    expect(listed.flatMap((g) => g.types).map((t) => `${t.key} ${t.type.name}`)).toEqual([
      '1 Theft',
      '2 Welfare check',
    ]);
  });

  it('narrows by every word typed, in the name or the hint, and a type keeps its key', () => {
    expect(listTypes(twelve, ' car ').flatMap((g) => g.types.map((t) => `${t.key} ${t.type.name}`))).toEqual([
      '2 Vehicle burglary',
    ]);
    expect(listTypes(twelve, 'BURG').flatMap((g) => g.types.map((t) => t.type.name))).toEqual([
      'Vehicle burglary',
      'Burglary',
    ]);
    expect(listTypes(twelve, 'home burg').flatMap((g) => g.types.map((t) => t.type.name))).toEqual(['Burglary']);
    expect(listTypes(twelve, 'robbery')).toEqual([]);
  });

  it('leaves out a group with nothing left, and never a type of a group it has no words for', () => {
    expect(listTypes(twelve, 'welfare').map((g) => g.id)).toEqual(['NoCrime']);
    const listed = listTypes([type('Theft'), type('Parade', 'Events')]);
    expect(listed.map((g) => g.label)).toEqual(['What happened?', 'Events']);
  });

  it('starts a type by its number only while nothing is typed', () => {
    expect(typeForKey(twelve, '2', '')?.name).toBe('Vehicle burglary');
    expect(typeForKey(twelve, '9', '')?.name).toBe('Missing person or runaway');
    expect(typeForKey(twelve, '2', 'b')).toBeUndefined();
    expect(typeForKey(twelve, '0', '')).toBeUndefined();
    expect(typeForKey(twelve, 'a', '')).toBeUndefined();
    expect(typeForKey(twelve.slice(0, 3), '4', '')).toBeUndefined();
  });
});
