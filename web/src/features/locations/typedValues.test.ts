import { splitTyped, typedValues } from './NewLocationDialog';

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

describe('what was typed, on the form', () => {
  const lists = {
    directions: [{ id: 'n', value: 'N', label: 'N' }],
    streetTypes: [{ id: 'st', value: 'St', label: 'St' }],
  } as unknown as Parameters<typeof typedValues>[1];

  it('takes the direction and type from the agency’s lists, so that the index finds the street', () => {
    expect(typedValues('1200 N Main St', lists)).toEqual({
      streetNumber: '1200',
      preDirectionId: 'n',
      streetAddress: 'Main',
      streetTypeId: 'st',
      postDirectionId: '',
    });
  });

  it.each(['N', 'St'])(
    'keeps a street that is only "%s" as its name, and not as its direction or type too',
    (street) => {
      expect(typedValues(`1200 ${street}`, lists)).toEqual({ streetNumber: '1200', streetAddress: street });
    },
  );

  it('leaves two streets as typed, for the form to offer as an intersection', () => {
    expect(typedValues('15th St & K Ave', lists)).toEqual({ streetAddress: '15th St & K Ave' });
  });
});
