// A motor vehicle stop's data on screen (roadmap 1.17, A2, A3): the answers as a form holds them, which questions follow
// from which, and the answers as the server takes them. The codes and their words are the state's, from
// GET /field-contacts/options; nothing here names a state, a code or a law. The server decides what is missing.
import { yesNoText, yesNoValue } from '../../components/ChoiceField';
import { ApiProblem } from '../../api/problems';
import type { StopAnswers, StopDataOptions } from './api';

/** FieldContactStopData.DescriptionMaxLength: the two typed answers. */
export const stopTextMax = 200;

/** The answers on screen: a code or "yes"/"no", "" while a question is not answered. */
export interface StopValues {
  placeKind: string;
  raceOrEthnicityKnownBefore: string;
  raceOrEthnicity: string;
  raceOrEthnicitySource: string;
  gender: string;
  reason: string;
  searched: string;
  searchReason: string;
  searchConsented: string;
  contrabandFound: string;
  contrabandKind: string;
  contrabandDescription: string;
  contrabandLedToArrest: string;
  result: string;
  arrestBasis: string;
  offenseChargeId: string;
  /** The charge chosen, in words; never sent. */
  offenseCharge: string;
  offenseText: string;
  forceUsed: string;
  injuryTo: string;
}

export const noStopAnswers: StopValues = {
  placeKind: '',
  raceOrEthnicityKnownBefore: '',
  raceOrEthnicity: '',
  raceOrEthnicitySource: '',
  gender: '',
  reason: '',
  searched: '',
  searchReason: '',
  searchConsented: '',
  contrabandFound: '',
  contrabandKind: '',
  contrabandDescription: '',
  contrabandLedToArrest: '',
  result: '',
  arrestBasis: '',
  offenseChargeId: '',
  offenseCharge: '',
  offenseText: '',
  forceUsed: '',
  injuryTo: '',
};

export function stopValues(
  answers: StopAnswers | null | undefined,
  offenseCharge: string | null | undefined,
): StopValues {
  if (!answers) return noStopAnswers;
  return {
    placeKind: answers.placeKind ?? '',
    raceOrEthnicityKnownBefore: yesNoText(answers.raceOrEthnicityKnownBefore),
    raceOrEthnicity: answers.raceOrEthnicity ?? '',
    raceOrEthnicitySource: answers.raceOrEthnicitySource ?? '',
    gender: answers.gender ?? '',
    reason: answers.reason ?? '',
    searched: yesNoText(answers.searched),
    searchReason: answers.searchReason ?? '',
    searchConsented: yesNoText(answers.searchConsented),
    contrabandFound: yesNoText(answers.contrabandFound),
    contrabandKind: answers.contrabandKind ?? '',
    contrabandDescription: answers.contrabandDescription ?? '',
    contrabandLedToArrest: yesNoText(answers.contrabandLedToArrest),
    result: answers.result ?? '',
    arrestBasis: answers.arrestBasis ?? '',
    offenseChargeId: answers.offenseChargeId ?? '',
    offenseCharge: offenseCharge ?? '',
    offenseText: answers.offenseText ?? '',
    forceUsed: yesNoText(answers.forceUsed),
    injuryTo: answers.injuryTo ?? '',
  };
}

/** Which of the questions that depend on another answer are asked now. */
export function asked(v: StopValues, options: StopDataOptions) {
  const searched = v.searched === 'yes';
  const searchReason = options.searchReasons.find((r) => r.code === v.searchReason);
  const found = searched && v.contrabandFound === 'yes';
  const arrest = options.results.find((r) => r.code === v.result)?.includesArrest ?? false;
  return {
    search: searched,
    /** Consent as the reason answers it by itself, so it is not asked. */
    consent: searched && searchReason !== undefined && !searchReason.isConsent,
    contraband: found,
    /** Not asked where the result chosen says no arrest was made: the answer could only be no. */
    ledToArrest: found && (arrest || v.result === ''),
    arrest,
    injury: v.forceUsed === 'yes',
    /** The officer says in words what justified it: a search on this reason, or force (A7 b). */
    typedBasis: (searched && searchReason?.needsTypedBasis === true) || v.forceUsed === 'yes',
    includesCitation: options.results.find((r) => r.code === v.result)?.includesCitation ?? false,
  };
}

const text = (v: string) => v.trim() || null;

/**
 * The answers as the server takes them, whole. An answer left under a question that is no longer asked (a search's reason
 * once no search was made) is left out: the server refuses one that another answer contradicts. A text withheld from
 * this reader is sent back as it came, whatever else changed, so that nobody clears what they were not shown.
 */
export function toAnswers(v: StopValues, options: StopDataOptions, held?: { textWithheld: boolean }): StopAnswers {
  const ask = asked(v, options);
  const withheld = held?.textWithheld ?? false;
  const charge = ask.arrest ? text(v.offenseChargeId) : null;
  return {
    placeKind: text(v.placeKind),
    raceOrEthnicityKnownBefore: yesNoValue(v.raceOrEthnicityKnownBefore),
    raceOrEthnicity: text(v.raceOrEthnicity),
    raceOrEthnicitySource: text(v.raceOrEthnicitySource),
    gender: text(v.gender),
    reason: text(v.reason),
    searched: yesNoValue(v.searched),
    searchReason: ask.search ? text(v.searchReason) : null,
    // Nothing for a search on consent: the server answers it.
    searchConsented: ask.consent ? yesNoValue(v.searchConsented) : null,
    contrabandFound: ask.search ? yesNoValue(v.contrabandFound) : null,
    contrabandKind: ask.contraband ? text(v.contrabandKind) : null,
    contrabandDescription: ask.contraband || withheld ? text(v.contrabandDescription) : null,
    contrabandLedToArrest: ask.contraband ? (ask.ledToArrest ? yesNoValue(v.contrabandLedToArrest) : false) : null,
    result: text(v.result),
    arrestBasis: ask.arrest ? text(v.arrestBasis) : null,
    offenseChargeId: charge,
    offenseText: withheld || (ask.arrest && !charge) ? text(v.offenseText) : null,
    forceUsed: yesNoValue(v.forceUsed),
    injuryTo: ask.injury ? text(v.injuryTo) : null,
  };
}

/** Whether the two forms' answers differ, by what would be sent. */
export const sameAnswers = (a: StopAnswers, b: StopAnswers) => JSON.stringify(a) === JSON.stringify(b);

/** Whether any question is answered. */
export const anyAnswer = (v: StopValues) => Object.values(v).some((x) => x !== '');

/**
 * How many of the questions asked now are still unanswered, for a note beside the buttons. The server says which are
 * missing once it is saved; a linked arrest's charges answer the offense, which `chargesKnown` says of an arrest's page.
 */
export function unansweredCount(v: StopValues, options: StopDataOptions, chargesKnown = false): number {
  const ask = asked(v, options);
  const questions: boolean[] = [
    v.placeKind === '',
    v.raceOrEthnicityKnownBefore === '',
    v.raceOrEthnicity === '',
    v.raceOrEthnicitySource === '',
    v.gender === '',
    v.reason === '',
    v.searched === '',
    ask.search && v.searchReason === '',
    ask.consent && v.searchConsented === '',
    ask.search && v.contrabandFound === '',
    ask.contraband && v.contrabandKind === '',
    ask.ledToArrest && v.contrabandLedToArrest === '',
    v.result === '',
    ask.arrest && v.arrestBasis === '',
    ask.arrest && !chargesKnown && v.offenseChargeId === '' && v.offenseText.trim() === '',
    v.forceUsed === '',
    ask.injury && v.injuryTo === '',
  ];
  return questions.filter(Boolean).length;
}

/** The questions, as the fields and the read-only view name them. */
export const stopLabels: Record<Exclude<keyof StopValues, 'offenseCharge'>, string> = {
  placeKind: 'Kind of road or place',
  raceOrEthnicityKnownBefore: 'Was the driver’s race or ethnicity known before the stop?',
  raceOrEthnicity: 'Driver’s race or ethnicity',
  raceOrEthnicitySource: 'How the race or ethnicity is known',
  gender: 'Driver’s gender',
  reason: 'Reason for the stop',
  searched: 'Was a search made?',
  searchReason: 'Reason for the search',
  searchConsented: 'Did the driver consent to the search?',
  contrabandFound: 'Was contraband or other evidence found?',
  contrabandKind: 'Main kind found',
  contrabandDescription: 'What was found',
  contrabandLedToArrest: 'Did what was found lead to an arrest?',
  result: 'Result of the stop',
  arrestBasis: 'What the arrest was based on',
  offenseChargeId: 'Offense charged',
  offenseText: 'Offense charged, typed',
  forceUsed: 'Was physical force that resulted in bodily injury used?',
  injuryTo: 'Who was injured?',
};

/** The errors of a refused save that name a stop's answers (`StopData.Result`), by answer; the others by themselves. */
export function stopErrors(e: unknown): { errors: Partial<Record<keyof StopValues, string>>; other: string[] } {
  const errors: Partial<Record<keyof StopValues, string>> = {};
  const other: string[] = [];
  const all = e instanceof ApiProblem ? (e.problem.errors ?? {}) : {};
  for (const [name, messages] of Object.entries(all)) {
    const answer = /(?:^|\.)StopData\.(\w+)$/i.exec(name)?.[1];
    const key = answer ? `${answer.charAt(0).toLowerCase()}${answer.slice(1)}` : '';
    if (key in noStopAnswers) errors[key as keyof StopValues] = messages[0] ?? '';
    else other.push(...messages);
  }
  return { errors, other };
}

/** The answers' errors as entries of the form's summary (`stop.result`), each a link to its question. */
export function stopSummary(errors: Partial<Record<keyof StopValues, string>>) {
  const entries = Object.entries(errors).filter(([, message]) => message);
  return {
    errors: Object.fromEntries(entries.map(([k, message]) => [`stop.${k}`, { message }])),
    labels: Object.fromEntries(entries.map(([k]) => [`stop.${k}`, stopLabels[k as keyof typeof stopLabels] ?? k])),
  };
}
