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
it('opens no property on a report of no crime, and nothing for a part this page does not know', () => {
  expect(openedParts('Information', ['SomethingNew'])).toEqual(['narratives', 'people']);
});
