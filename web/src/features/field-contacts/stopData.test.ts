// Which of a stop's questions follow from which, and what is sent (roadmap 1.17, A2, A3): the server refuses an answer
// that another contradicts, so one left under a question no longer asked is not sent.
import { ApiProblem } from '../../api/problems';
import { asked, noStopAnswers, stopErrors, stopSummary, stopValues, toAnswers, unansweredCount } from './stopData';
import { stopOptions as options } from './testData';

const v = (change: Partial<typeof noStopAnswers>) => ({ ...noStopAnswers, ...change });
/** Every question of an ordinary stop answered. */
const ordinary = v({
  placeKind: 'CITY',
  raceOrEthnicityKnownBefore: 'no',
  raceOrEthnicity: 'R1',
  raceOrEthnicitySource: 'SAID',
  gender: 'G1',
  reason: 'MOVING',
  searched: 'no',
  result: 'WARN',
  forceUsed: 'no',
});

describe('the questions that follow from an answer', () => {
  it('asks nothing of a search, an arrest or an injury until one is said to have happened', () => {
    expect(asked(noStopAnswers, options)).toMatchObject({
      search: false,
      consent: false,
      contraband: false,
      ledToArrest: false,
      arrest: false,
      injury: false,
      typedBasis: false,
    });
    expect(unansweredCount(noStopAnswers, options)).toBe(9);
    expect(unansweredCount(ordinary, options)).toBe(0);
  });

  it('asks for consent on every reason for a search but consent itself', () => {
    expect(asked(v({ searched: 'yes', searchReason: 'CONSENT' }), options).consent).toBe(false);
    expect(asked(v({ searched: 'yes', searchReason: 'CAUSE' }), options)).toMatchObject({
      consent: true,
      typedBasis: true,
    });
    expect(asked(v({ searched: 'yes' }), options).consent).toBe(false);
  });

  it('asks whether a find led to an arrest unless the result says there was none', () => {
    const found = { searched: 'yes', contrabandFound: 'yes' };
    expect(asked(v(found), options).ledToArrest).toBe(true);
    expect(asked(v({ ...found, result: 'ARREST' }), options).ledToArrest).toBe(true);
    expect(asked(v({ ...found, result: 'WARN' }), options).ledToArrest).toBe(false);
  });

  it('counts the offense as answered by the charges of a linked arrest', () => {
    const arrest = { ...ordinary, result: 'ARREST', arrestBasis: 'PENAL' };
    expect(unansweredCount(arrest, options)).toBe(1);
    expect(unansweredCount(arrest, options, true)).toBe(0);
    expect(unansweredCount({ ...arrest, offenseText: 'Theft' }, options)).toBe(0);
  });
});

describe('what is sent', () => {
  it('leaves out the answers under a question that is no longer asked', () => {
    const sent = toAnswers(
      {
        ...ordinary,
        searchReason: 'CAUSE',
        searchConsented: 'yes',
        contrabandFound: 'yes',
        contrabandKind: 'DRUGS',
        contrabandDescription: 'A bag',
        contrabandLedToArrest: 'yes',
        arrestBasis: 'PENAL',
        offenseChargeId: 'ch1',
        offenseText: 'Theft',
        injuryTo: 'DRIVER',
      },
      options,
    );
    expect(sent).toMatchObject({
      searched: false,
      searchReason: null,
      searchConsented: null,
      contrabandFound: null,
      contrabandKind: null,
      contrabandDescription: null,
      contrabandLedToArrest: null,
      arrestBasis: null,
      offenseChargeId: null,
      offenseText: null,
      forceUsed: false,
      injuryTo: null,
    });
  });

  it('sends no answer as null, never as no', () => {
    const sent = toAnswers(noStopAnswers, options);
    expect(Object.values(sent).every((x) => x === null)).toBe(true);
  });

  it('says no arrest followed from a find where the result has none, and nothing for consent on consent', () => {
    const sent = toAnswers(
      { ...ordinary, searched: 'yes', searchReason: 'CONSENT', contrabandFound: 'yes', contrabandKind: 'DRUGS' },
      options,
    );
    expect(sent).toMatchObject({ searchConsented: null, contrabandLedToArrest: false });
  });

  it('prefers the charge chosen to an offense typed', () => {
    const sent = toAnswers({ ...ordinary, result: 'ARREST', offenseChargeId: 'ch1', offenseText: 'Theft' }, options);
    expect(sent).toMatchObject({ offenseChargeId: 'ch1', offenseText: null });
  });

  it('sends no text under a question no longer asked: the server refuses to lose one it did not show', () => {
    const texts = { contrabandDescription: 'Bag of [name]', offenseText: 'Theft' };
    const found = { ...ordinary, ...texts, searched: 'yes', searchReason: 'CONSENT', contrabandFound: 'yes' };
    expect(toAnswers({ ...found, result: 'ARREST' }, options)).toMatchObject(texts);
    expect(toAnswers({ ...found, result: 'WARN' }, options)).toMatchObject({ ...texts, offenseText: null });
  });

  it('gives back what it read', () => {
    const answers = toAnswers({ ...ordinary, result: 'ARREST', arrestBasis: 'PENAL', offenseText: 'Theft' }, options);
    expect(toAnswers(stopValues(answers, null), options)).toEqual(answers);
  });
});

it('puts a refusal of an answer on its question and the rest in the summary', () => {
  const refused = stopErrors(
    new ApiProblem(400, {
      status: 400,
      code: 'validation',
      errors: { 'StopData.Result': ['Say how it ended.'], 'Vehicle.PlateNumber': ['Too long.'] },
    }),
  );
  expect(refused).toEqual({ errors: { result: 'Say how it ended.' }, other: ['Too long.'] });
  expect(stopSummary(refused.errors)).toEqual({
    errors: { 'stop.result': { message: 'Say how it ended.' } },
    labels: { 'stop.result': 'Result of the stop' },
  });
});
