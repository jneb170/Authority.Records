import type { IncidentNibrs, NibrsCodeLists } from '../nibrs/api';
import { answersToFollow, followedText, type FollowedAnswer } from './follow';

type Listed = NonNullable<IncidentNibrs['filledAnswers']>['answers'];
const on = (entryId: string | null, ...answers: string[]): Listed =>
  answers.map((answer) => ({ answer, entryId, kind: 'FromEntries' }));

const offense = (id: string, offenseCode: string, details: object = {}, propertyLoss: string | null = null) => ({
  id,
  offenseCode,
  offenseName: 'Theft',
  crimeAgainst: 'Property',
  details: { attemptedCompleted: 'A', locationType: '18', offenderSuspectedOfUsing: ['N'], ...details },
  propertyLoss,
});
const stolen = (...codes: string[]) => ({
  withheld: false,
  drugPriority: null,
  segments: [{ lossType: '7', descriptions: codes.map((code) => ({ code })) }],
});

/** An attempt with nothing taken and nobody seen, every answer of it filled in, but for what a test says. */
const draft = (over: object = {}) =>
  ({
    offenses: [offense('o1', '23F', {}, '1')],
    victims: [{ id: 'v1', sequenceLabel: '001', details: { offenseCodes: ['23F'], victimType: 'I' } }],
    offenders: [{ id: 'f0', isUnknown: true }],
    administrative: { cargoTheft: false, usesCargoTheft: true },
    property: { withheld: false, drugPriority: null, segments: [] },
    filledAnswers: { answers: [...on('o1', '7', '8', '9', '14'), ...on('v1', '24', '25'), ...on(null, '2A')] },
    ...over,
  }) as unknown as IncidentNibrs;
const nowhere = { premiseType: undefined };

describe('answersToFollow', () => {
  it('asks for nothing while every answer says what the report does', () => {
    expect(answersToFollow(draft(), nowhere)).toEqual([]);
    expect(answersToFollow(draft(), { premiseType: '18' })).toEqual([]);
  });

  it('makes an attempt with nothing taken completed, and takes None off, once an item was taken', () => {
    expect(answersToFollow(draft({ property: stolen('07') }), nowhere)).toEqual([
      { answer: '7', entryId: 'o1', value: 'C' },
      { answer: '14', entryId: 'o1', value: null },
    ]);
  });

  it('does so on every kind of theft, not on those from a car alone', () => {
    for (const code of ['23A', '23B', '23C', '23D', '23E', '23G', '23H'])
      expect(
        answersToFollow(
          draft({ offenses: [offense('o1', code, {}, '1')], victims: [], property: stolen('07') }),
          nowhere,
        ),
      ).toEqual([
        { answer: '7', entryId: 'o1', value: 'C' },
        { answer: '14', entryId: 'o1', value: null },
      ]);
  });

  it('counts no item found or seized, no stolen vehicle, and no property the user may not read', () => {
    const found = { withheld: false, segments: [{ lossType: '5', descriptions: [{ code: '07' }] }] };
    for (const property of [found, stolen('03'), { withheld: true, segments: null }, null])
      expect(answersToFollow(draft({ property }), nowhere)).toEqual([]);
  });

  it('does so on a burglary, a vehicle taken in it among its items', () => {
    const burglary = (over: object) => draft({ offenses: [offense('o1', '220', {}, '1')], victims: [], ...over });
    const now = [
      { answer: '7', entryId: 'o1', value: 'C' },
      { answer: '14', entryId: 'o1', value: null },
    ];
    for (const code of ['07', '37'])
      expect(answersToFollow(burglary({ property: stolen(code) }), nowhere)).toEqual(now);
    // Beside a vehicle theft the vehicle is that offense's.
    const offenses = [offense('o1', '220', {}, '1'), offense('o2', '240')];
    expect(answersToFollow(burglary({ offenses, property: stolen('37') }), nowhere)).toEqual([]);
    expect(answersToFollow(burglary({ offenses, property: stolen('37', '07') }), nowhere)).toEqual(now);
    // Beside a theft or a robbery an item is that offense's: an attempt to get in stays one.
    const besideRobbery = [offense('o1', '220', {}, '1'), offense('o2', '120')];
    for (const code of ['07', '03', '37'])
      expect(answersToFollow(burglary({ offenses: besideRobbery, property: stolen(code) }), nowhere)).toEqual([]);
    const besideTheft = [offense('o1', '220', {}, '1'), offense('o2', '23H')];
    expect(answersToFollow(burglary({ offenses: besideTheft, property: stolen('07') }), nowhere)).toEqual([]);
    // A theft cannot hold a vehicle, so that one was taken in the burglary.
    expect(answersToFollow(burglary({ offenses: besideTheft, property: stolen('03') }), nowhere)).toEqual(now);
  });

  it('does so on a stolen vehicle once a motor vehicle was taken, by nothing else, and not beside a robbery', () => {
    const vehicle = (over: object) => draft({ offenses: [offense('o1', '240', {}, '1')], victims: [], ...over });
    for (const code of ['03', '05', '24', '28', '37'])
      expect(answersToFollow(vehicle({ property: stolen(code) }), nowhere)).toEqual([
        { answer: '7', entryId: 'o1', value: 'C' },
        { answer: '14', entryId: 'o1', value: null },
      ]);
    for (const code of ['07', '78']) expect(answersToFollow(vehicle({ property: stolen(code) }), nowhere)).toEqual([]);
    const robbery = [offense('o1', '240', {}, '1'), offense('o2', '120')];
    expect(answersToFollow(vehicle({ offenses: robbery, property: stolen('03') }), nowhere)).toEqual([]);
  });

  it('does so on a fraud, a car got by it among its items, and not beside a theft that can hold the item', () => {
    const fraud = (over: object) => draft({ offenses: [offense('o1', '26A', {}, '1')], victims: [], ...over });
    const now = [
      { answer: '7', entryId: 'o1', value: 'C' },
      { answer: '14', entryId: 'o1', value: null },
    ];
    for (const code of ['20', '66', '03'])
      expect(answersToFollow(fraud({ property: stolen(code) }), nowhere)).toEqual(now);
    const besideTheft = [offense('o1', '26B', {}, '1'), offense('o2', '23A')];
    expect(answersToFollow(fraud({ offenses: besideTheft, property: stolen('09') }), nowhere)).toEqual([]);
    // Nor beside a burglary: a card stolen from a house does not say that it was used.
    const besideBurglary = [offense('o1', '26B', {}, '1'), offense('o2', '220')];
    expect(answersToFollow(fraud({ offenses: besideBurglary, property: stolen('09') }), nowhere)).toEqual([]);
  });

  it('empties "not suspected of using" where a phone or a computer was the means', () => {
    const nibrs = draft({ offenses: [offense('o1', '26E')], victims: [] });
    const wanted = answersToFollow(nibrs, nowhere);
    expect(wanted).toEqual([{ answer: '8', entryId: 'o1', value: null }]);
    expect(answersToFollow(draft({ offenses: [offense('o1', '26A')], victims: [] }), nowhere)).toEqual([]);
  });

  it('leaves "Online" where the place of the report changes: it is how it was done', () => {
    const online = draft({
      offenses: [offense('o1', '26E', { locationType: '58' })],
      victims: [],
      filledAnswers: { answers: on('o1', '9') },
    });
    expect(answersToFollow(online, { premiseType: '20', kindsBefore: ['18'] })).toEqual([]);
    expect(answersToFollow(online, { premiseType: undefined, kindsBefore: ['18'] })).toEqual([]);
  });

  it('leaves another offense of the report as the officer entered it', () => {
    const nibrs = draft({
      offenses: [offense('o1', '290', {}, '1')],
      property: stolen('07'),
      filledAnswers: { answers: on('o1', '7', '14') },
    });
    expect(answersToFollow(nibrs, nowhere)).toEqual([]);
  });

  it('empties it on every offense once one says that they used the drugs, and says why', () => {
    const with_ = (...criminalActivities: string[]) =>
      draft({
        offenses: [offense('o1', '35A', { criminalActivities }), offense('o2', '520', { criminalActivities: ['U'] })],
        victims: [],
        filledAnswers: { answers: [...on('o1', '8'), ...on('o2', '8')] },
      });
    expect(answersToFollow(with_('P'), nowhere)).toEqual([]);
    const wanted = answersToFollow(with_('P', 'U'), nowhere);
    expect(wanted).toEqual([
      { answer: '8', entryId: 'o1', value: null },
      { answer: '8', entryId: 'o2', value: null },
    ]);
    const done = wanted.map((a) => ({ ...a, outcome: 'Followed' })) as FollowedAnswer[];
    expect(followedText(done, with_('P', 'U'), {} as NibrsCodeLists)).toContain('says that they used the drugs');
  });

  it('empties "not suspected of using" once the report no longer says that nobody was seen', () => {
    for (const offenders of [[], [{ id: 'f1', isUnknown: false }]])
      expect(answersToFollow(draft({ offenders }), nowhere)).toEqual([{ answer: '8', entryId: 'o1', value: null }]);
  });

  it('follows the kind of the place the report has now', () => {
    expect(answersToFollow(draft(), { premiseType: '20', kindsBefore: ['18'] })).toEqual([
      { answer: '9', entryId: 'o1', value: '20' },
    ]);
  });

  it('empties the kind of place that came from the place before, and keeps one the officer gave on the entry page', () => {
    // Any place it had since the answers were last in step: a follow that failed is made good by the next.
    for (const kindsBefore of [['18'], ['20', '18']])
      expect(answersToFollow(draft(), { premiseType: undefined, kindsBefore })).toEqual([
        { answer: '9', entryId: 'o1', value: null },
      ]);
    expect(answersToFollow(draft(), { premiseType: undefined, kindsBefore: [] })).toEqual([]);
    expect(answersToFollow(draft(), { premiseType: undefined, kindsBefore: ['20'] })).toEqual([]);
  });

  it('connects a victim of this theft to its other offense, and to no other offense', () => {
    const offenses = [offense('o1', '23F', {}, '1'), offense('o2', '23G'), offense('o3', '290')];
    expect(answersToFollow(draft({ offenses }), nowhere)).toEqual([{ answer: '24', entryId: 'v1', value: '23F,23G' }]);
    const other = [{ id: 'v1', details: { offenseCodes: ['290'] } }];
    expect(answersToFollow(draft({ offenses, victims: other }), nowhere)).toEqual([]);
  });

  it('takes an injury off once no offense the victim is connected to asks it, and never before that is known', () => {
    const rules = [
      { code: '13B', usesInjury: true },
      { code: '13C', usesInjury: false },
      { code: '23H', usesInjury: false },
    ];
    const hurt = (...offenseCodes: string[]) =>
      draft({
        offenses: offenseCodes.map((code, at) => offense(`o${at}`, code)),
        victims: [{ id: 'v1', sequenceLabel: '001', details: { offenseCodes, injuries: ['M', 'B'] } }],
        filledAnswers: { answers: on('v1', '33') },
      });
    const off = [{ answer: '33', entryId: 'v1', value: null }];
    expect(answersToFollow(hurt('13C'), nowhere, rules)).toEqual(off);
    expect(answersToFollow(hurt('23H'), nowhere, rules)).toEqual(off);
    for (const stays of [hurt('13B'), hurt('13B', '23H'), hurt(), hurt('120')])
      expect(answersToFollow(stays, nowhere, rules)).toEqual([]);
    expect(answersToFollow(hurt('13C'), nowhere)).toEqual([]);
  });

  it('connects society, filled in, to each offense of what was found, and to no other', () => {
    const found = (victims: object, listed: Listed) =>
      draft({
        offenses: [offense('o1', '35A'), offense('o2', '520'), offense('o3', '23F')],
        victims: [{ id: 'v1', sequenceLabel: '001', details: victims }],
        administrative: { cargoTheft: false, usesCargoTheft: true },
        filledAnswers: { answers: listed },
      });
    const society = { offenseCodes: ['35A'], victimType: 'S' };
    expect(answersToFollow(found(society, on('v1', '24', '25')), nowhere)).toEqual([
      { answer: '24', entryId: 'v1', value: '35A,520' },
    ]);
    // Its offenses are the officer's own once they changed them.
    expect(answersToFollow(found(society, on('v1', '25')), nowhere)).toEqual([]);
    // A person on a draft whose type was changed is made the victim of no more of them.
    expect(answersToFollow(found({ ...society, victimType: 'I' }, on('v1', '24')), nowhere)).toEqual([]);
  });

  it('takes the cargo answer off with the last offense that asks it', () => {
    const administrative = { cargoTheft: false, usesCargoTheft: false };
    expect(answersToFollow(draft({ administrative }), nowhere)).toEqual([{ answer: '2A', entryId: null, value: null }]);
  });

  it('never names an answer the officer chose', () => {
    const everything = {
      property: stolen('07'),
      offenders: [],
      administrative: { cargoTheft: false, usesCargoTheft: false },
    };
    const place = { premiseType: '20' };
    expect(answersToFollow(draft({ ...everything, filledAnswers: null }), place)).toEqual([]);
    expect(answersToFollow(draft({ ...everything, filledAnswers: { answers: on('v1', '25') } }), place)).toEqual([]);
  });
});

describe('followedText', () => {
  const list = (codes: Record<string, string>) => ({
    codes: Object.entries(codes).map(([code, meaning]) => ({ code, meaning })),
  });
  const lists = {
    attemptedCompleted: list({ A: 'Attempted', C: 'Completed' }),
    locationType: list({ '18': 'Parking Lot/Garage', '20': 'Residence/Home' }),
  } as unknown as NibrsCodeLists;
  const row = (answer: string, value: string | null, outcome = 'Followed', entryId = 'o1'): FollowedAnswer => ({
    answer,
    entryId,
    outcome,
    value,
  });

  it('says what changed, once for two offenses', () => {
    const nibrs = draft({ offenses: [offense('o1', '23F'), offense('o2', '23G')] });
    expect(followedText([row('7', 'C'), row('7', 'C', 'Followed', 'o2'), row('9', '20')], nibrs, lists)).toBe(
      'Updated after your change: attempted is now completed; the kind of place is now Residence/Home.',
    );
  });

  it('says why the kind of place is empty in words that hold where the place was cleared, too', () => {
    expect(followedText([row('9', null)], draft(), lists)).toBe(
      'Updated after your change: the kind of place is no longer answered, since it was that of the place the report had before.',
    );
  });

  it('says whose injury is no longer answered, and why', () => {
    expect(followedText([row('33', null, 'Followed', 'v1')], draft(), lists)).toBe(
      'Updated after your change: the injury of victim 001 is no longer answered, since no offense they are connected to asks it.',
    );
  });

  it('says nothing of an answer that did not change', () => {
    const left = ['Unchanged', 'NotListed', 'Differs', 'Kept'].map((outcome) => row('7', null, outcome));
    expect(followedText(left, draft(), lists)).toBeUndefined();
  });
});
