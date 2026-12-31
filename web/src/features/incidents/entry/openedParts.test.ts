import { expect, it } from 'vitest';
import { openedParts } from './openedParts';

it('opens who, what was taken and the narrative of a crime, and the parts the agency chose', () => {
  expect(openedParts('Theft', [])).toEqual(['narratives', 'people', 'property']);
  expect(openedParts('Theft', ['SuspectVehicle', 'Witness', 'Files', 'Evidence', 'Arrest'])).toEqual([
    'narratives',
    'people',
    'property',
    'vehicles',
    'attachments',
    'arrests',
  ]);
});
it('opens who and the narrative of an assault, which asks nothing of what was taken', () => {
  expect(openedParts('Assault', [])).toEqual(['narratives', 'people']);
  expect(openedParts('Assault', ['Evidence', 'Pseudonym', 'Arrest'])).toEqual([
    'narratives',
    'people',
    'property',
    'arrests',
  ]);
});
it('opens the vehicles of a stolen vehicle too, where one nobody took stands', () => {
  expect(openedParts('StolenVehicle', [])).toEqual(['narratives', 'people', 'property', 'vehicles']);
});
it('opens no property on a report of no crime, and nothing for a part this page does not know', () => {
  expect(openedParts('Information', ['SomethingNew'])).toEqual(['narratives', 'people']);
});
it('opens property on a report of found property, and not on the other reports of no crime', () => {
  expect(openedParts('FoundProperty', [])).toEqual(['narratives', 'people', 'property']);
  expect(openedParts('MissingPerson', [])).toEqual(['narratives', 'people']);
  expect(openedParts('WelfareCheck', [])).toEqual(['narratives', 'people']);
});
