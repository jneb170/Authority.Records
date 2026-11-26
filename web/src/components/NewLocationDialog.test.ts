import { splitTyped } from './NewLocationDialog';

describe('a new location from the typed text', () => {
  it.each([
    ['1200 Main St', { streetNumber: '1200', streetAddress: 'Main St' }],
    ['12B Elm', { streetNumber: '12B', streetAddress: 'Elm' }],
    ['Main St', { streetNumber: '', streetAddress: 'Main St' }],
    ['  1200  ', { streetNumber: '', streetAddress: '1200' }],
  ])('%s', (typed, expected) => {
    expect(splitTyped(typed)).toEqual(expected);
  });
});
