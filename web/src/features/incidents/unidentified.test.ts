// The unidentified person's form, before anything is sent (usability item 5): its checks in the server's words, the name
// record it creates, and the report row's save that carries the estimated age and description.
import {
  emptyUnidentified,
  unidentifiedFieldFor,
  unidentifiedIssues,
  unidentifiedLastName,
  unidentifiedNameRequest,
  unidentifiedRowRequest,
  rowDetailsText,
} from './unidentified';

const values = (over: Partial<typeof emptyUnidentified> = {}) => ({ ...emptyUnidentified, ...over });

describe('the unidentified person form', () => {
  it('words what the row was to keep, to give again when its save was refused', () => {
    expect(rowDetailsText(values({ ageLow: '20', ageHigh: '30', description: ' Red hoodie ' }))).toBe(
      'about 20 to 30; “Red hoodie”',
    );
    expect(rowDetailsText(values({ ageHigh: '25' }))).toBe('about 25');
    expect(rowDetailsText(values({ ageLow: '25', ageHigh: '25' }))).toBe('about 25');
    expect(rowDetailsText(emptyUnidentified)).toBe('');
  });

  it('checks height, weight, the estimated ages and the description in the validators’ words', () => {
    expect(unidentifiedIssues(emptyUnidentified)).toEqual({});
    expect(
      unidentifiedIssues(
        values({ height: '510', weightLbs: '180', ageLow: '20', ageHigh: '30', description: 'Hoodie' }),
      ),
    ).toEqual({});
    const issues = unidentifiedIssues(
      values({ height: 'tall', weightLbs: '0', ageLow: '30', ageHigh: '20', description: 'x'.repeat(2001) }),
    );
    expect(issues.height).toBeDefined();
    expect(issues.weightLbs).toBe('Weight must be between 1 and 1000 lbs.');
    expect(issues.ageLow).toBe('The lower estimated age cannot be above the higher one.');
    expect(issues.description).toBe('The description at the time cannot be longer than 2000 characters.');
    expect(unidentifiedIssues(values({ weightLbs: '1001', ageHigh: '121' }))).toEqual({
      weightLbs: 'Weight must be between 1 and 1000 lbs.',
      ageHigh: 'An estimated age must be between 0 and 120.',
    });
    expect(unidentifiedIssues(values({ ageLow: 'twenty' })).ageLow).toBe(
      'An estimated age must be a whole number of years.',
    );
  });

  it('creates a person marked unidentified, with how they looked and nothing that identifies them', () => {
    expect(
      unidentifiedNameRequest(
        values({
          sexId: 'sex-m',
          raceId: 'race-w',
          ethnicityId: '',
          height: '5\'10"',
          weightLbs: ' 180 ',
          hairColorId: 'hair-brn',
          eyeColorId: '',
          ageLow: '20',
          description: 'Red hoodie',
        }),
      ),
    ).toEqual({
      nameType: 'Person',
      isUnidentified: true,
      lastOrBusinessName: unidentifiedLastName,
      sexId: 'sex-m',
      raceId: 'race-w',
      ethnicityId: null,
      heightInches: 70,
      weightLbs: 180,
      hairColorId: 'hair-brn',
      eyeColorId: null,
      isCitizen: false,
      reviewedMatchNameIds: [],
      notDuplicateReason: null,
    });
    expect(unidentifiedNameRequest(emptyUnidentified)).toMatchObject({ heightInches: null, weightLbs: null });
  });

  it('saves the row only when an age or a description was given, in the role the person was added in', () => {
    expect(unidentifiedRowRequest(values({ sexId: 'sex-m', height: '510' }), 'role-s')).toBeUndefined();
    expect(unidentifiedRowRequest(values({ ageLow: '20', ageHigh: '30' }), 'role-s')).toEqual({
      roleId: 'role-s',
      statementTaken: null,
      estimatedAgeLow: 20,
      estimatedAgeHigh: 30,
      descriptionAtTime: null,
    });
    expect(unidentifiedRowRequest(values({ description: ' Red hoodie ' }), 'role-s')).toEqual({
      roleId: 'role-s',
      statementTaken: null,
      estimatedAgeLow: null,
      estimatedAgeHigh: null,
      descriptionAtTime: 'Red hoodie',
    });
  });

  it('places the name’s validation errors on their fields', () => {
    expect(unidentifiedFieldFor('HeightInches')).toBe('height');
    expect(unidentifiedFieldFor('request.WeightLbs')).toBe('weightLbs');
    expect(unidentifiedFieldFor('sexId')).toBe('sexId');
    expect(unidentifiedFieldFor('LastOrBusinessName')).toBeUndefined();
  });
});
