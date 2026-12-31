// The sentences that start a narrative from what was entered (roadmap 4.13, entry by type, E17, E18 and "The sentences"):
// fixed patterns, made in the browser, the same text for the same entries. A sentence is written only when everything in
// it was entered. Never in one: a pronoun, a date of birth, an identifier, a phone number, a code, a statute, the bias
// answer or the family violence answers; an item is written by its kind, make, model and colour, never from a field
// that holds a number (E18, rule 5).
import type { Location } from '../../../api/lookups';
import { entryCodes, type MethodOfEntry } from './burglary';
import type { Crime, WhoDidIt } from './fills';
import { drugInWords, isMeasured, isSeveral, weaponWords, type FoundWords } from './found';
import { fraudWords, type FraudAnswers } from './fraud';
import type { NoCrime } from './noCrime';
import type { VehicleWords } from './stolenVehicle';

export interface SentencePerson {
  /**
   * As the sentence names them: first name first where the page holds the name in its parts (`writtenName`), else as the
   * page shows them to this user, a pseudonym where the page shows one.
   */
  label: string;
  /** Withheld from this user: written by the role they hold, never by a stand-in word. */
  withheld?: boolean | undefined;
  /** Described and not identified. */
  unidentified?: boolean | undefined;
}

export interface SentencePlace {
  line: string;
  /** Not to be written: "the location" stands in its place. */
  withheld?: boolean | undefined;
}

export interface SentenceItem {
  /** The item's kind, in the list's words. */
  kind: string;
  /** And its code (data element 15), for a kind the list words as a class of buildings or vehicles. */
  code?: string | undefined;
  make: string;
  model: string;
  color: string;
  /** Whole dollars as typed, or empty. */
  value: string;
}

export interface SentenceEntries {
  /** Whoever holds the role Reporting Party; with none the first sentence has no speaker (E18, rule 3). */
  reportedBy: SentencePerson | undefined;
  /** The people in the role Victim, whom only an assault's sentences name. */
  victims: readonly SentencePerson[];
  /** The people in the role Suspect. */
  suspects: readonly SentencePerson[];
  /** The place by its streets (`writtenPlace`). */
  place: SentencePlace | undefined;
  /** "Last seen fine" and "Found", as the page shows a time. */
  from: string;
  to: string;
  anythingTaken: '' | 'yes' | 'no';
  /** What was taken, or, of vandalism, what was damaged. */
  items: readonly SentenceItem[];
  whoDidIt: WhoDidIt;
  /** A burglary's: whether they got in, and how. */
  gotIn?: '' | 'yes' | 'no';
  methodOfEntry?: MethodOfEntry;
  /** The people in the role of somebody missing or of a runaway. */
  missing?: readonly SentencePerson[];
  /** The people in the role Involved, which whoever was checked on is given. */
  involved?: readonly SentencePerson[];
  /** What was found: drugs, drug equipment and weapons. */
  found?: readonly FoundWords[];
  /** A fraud's: what kind it was. */
  kindOfFraud?: FraudAnswers['kindOfFraud'];
  /** A stolen vehicle's: the vehicle, whether they took it, and the day and the place it was found, if it was. */
  vehicle?: VehicleWords | undefined;
  tookVehicle?: '' | 'yes' | 'no';
  /** As the sentence writes a date; empty while it was not found. */
  foundOn?: string;
  foundAt?: SentencePlace | undefined;
}

/**
 * A place as a sentence writes it: by its streets, or its coordinates where they are all that says where it is. Never by its
 * name or its description, which can name a person ("Rosa Diaz residence") whom another report protects and whom this one
 * does not mention; and never by the "Named place" a user sees in place of a name withheld from them. A place with no street
 * of its own is "the location" (E18, rule 1).
 */
export function writtenPlace(place: Pick<Location, 'kind' | 'streetLine' | 'streets'>): SentencePlace {
  const line = (place.kind === 'CoordinatesOnly' ? place.streetLine : place.streets)?.trim() ?? '';
  return line ? { line } : { line, withheld: true };
}

/** "a, b and c". */
export const listed = (parts: readonly string[]) =>
  parts.length <= 1 ? (parts[0] ?? '') : `${parts.slice(0, -1).join(', ')} and ${parts[parts.length - 1]}`;

const upperFirst = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** One of each kind of vehicle and building: the list words them as a class ("Structures-Single Occupancy Dwellings"). */
const oneOf: Readonly<Record<string, string>> = {
  '03': 'automobile',
  '04': 'bicycle',
  '05': 'bus',
  '13': 'firearm',
  '24': 'motor vehicle',
  '25': 'purse or wallet',
  '28': 'recreational vehicle',
  '37': 'truck',
  '29': 'home',
  '30': 'residential building',
  '31': 'commercial building',
  '32': 'industrial building',
  '33': 'public building',
  '34': 'storage building',
  '35': 'structure',
};
/** What the list words as a class of things and not as what somebody lost, in the words of a sentence. */
const inWords: Readonly<Record<string, string>> = {
  '66': 'personal identifying information',
};
const withArticle = (words: string) => `${/^[aeiou]/i.test(words) ? 'an' : 'a'} ${words}`;

/** An item by its colour, make and model with its kind, or by its kind alone: "a black Dell Latitude (computer hardware/software)". */
export function itemWords(item: SentenceItem): string {
  const one = oneOf[item.code ?? ''];
  const kind = one ?? inWords[item.code ?? ''] ?? item.kind.trim().toLowerCase();
  const named = [item.color, item.make, item.model]
    .map((p) => p.trim())
    .filter(Boolean)
    .join(' ');
  if (!named) return one ? withArticle(one) : kind;
  // A color alone does not say what it is: "a blue automobile", not "a blue (automobile)"; "brown computer hardware/software".
  if (!item.make.trim() && !item.model.trim() && (one || kind))
    return one ? withArticle(`${named} ${one}`) : `${named} ${kind}`;
  return `${withArticle(named)}${kind ? ` (${kind})` : ''}`;
}

/**
 * "Was" or "were" of the items named. One item the list words as several ("identity documents", "credit/debit cards") takes "were",
 * unless it is said as one thing ("an Apple iPhone (portable electronic communications)", "a bicycle").
 */
const wasOrWere = (items: readonly SentenceItem[]) =>
  items.length > 1 || items.some((i) => /^(?!an? ).*s$/i.test(itemWords(i))) ? 'were' : 'was';

const dollars = (value: string) => Number(value.replace(/[,$\s]/g, ''));

/** The sum of the items that have a value, as "$1,250" ("$950.50" with cents), or undefined with fewer than two valued items. */
export function totalLoss(items: readonly SentenceItem[]): string | undefined {
  const values = valuesOf(items);
  return values.length < 2 ? undefined : written(values);
}

const valuesOf = (items: readonly SentenceItem[]) =>
  items.map((i) => dollars(i.value)).filter((n) => Number.isFinite(n) && n > 0);

function written(values: readonly number[]): string {
  const total = Math.round(values.reduce((sum, n) => sum + n, 0) * 100) / 100;
  const cents = Number.isInteger(total) ? 0 : 2;
  return `$${total.toLocaleString('en-US', { minimumFractionDigits: cents, maximumFractionDigits: cents })}`;
}

/** A time of the form (`yyyy-mm-ddThh:mm`) as a sentence writes it, by the agency's clock. */
export function writtenTime(local: string, clock: string | undefined): string {
  const found = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(local);
  if (!found) return '';
  const [, year, month, day, hour, minute] = found;
  const h = Number(hour);
  const time =
    clock === '12h' ? `${h % 12 === 0 ? 12 : h % 12}:${minute} ${h < 12 ? 'AM' : 'PM'}` : `${hour}:${minute}`;
  return `${month}/${day}/${year} at ${time}`;
}

/** A calendar date (`yyyy-mm-dd`) as a sentence writes it. */
export function writtenDate(date: string): string {
  const [, year, month, day] = /^(\d{4})-(\d{2})-(\d{2})/.exec(date) ?? [];
  return year ? `${month}/${day}/${year}` : '';
}

/**
 * A vehicle burglary's sentences, in order. The first says what happened, with its speaker when there is one; then the
 * loss, with two or more valued items; the last says what was answered to "Do we know who did it?", and nothing when it
 * was not answered (E18, rule 4).
 */
export function vehicleBurglarySentences(e: SentenceEntries): string[] {
  const where =
    e.from && e.to && ((place: string) => `from a vehicle parked at ${place} between ${e.from} and ${e.to}.`);
  return [...takenSentence(e, where, 'nothing was found taken'), ...lossAndSuspect(e)];
}

/** "Between" with both times and "on" with the first alone. */
const whenWords = (e: Pick<SentenceEntries, 'from' | 'to'>) =>
  e.from && e.to ? `between ${e.from} and ${e.to}` : e.from ? `on ${e.from}` : '';

/** Whoever reported it, as a sentence begins with them; undefined with nobody in that role. */
const speakerOf = (e: Pick<SentenceEntries, 'reportedBy'>) =>
  e.reportedBy ? (e.reportedBy.withheld ? 'The reporting person' : e.reportedBy.label) : undefined;

/** What was taken and from where, by whoever reported it, or with no speaker; nothing while a part of it was not entered. */
function takenSentence(
  e: SentenceEntries,
  where: '' | ((place: string) => string),
  nothing = 'nothing was taken',
): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const items = e.anythingTaken === 'yes' ? e.items : [];
  if (!where || !place || (e.anythingTaken !== 'no' && items.length === 0)) return [];
  const speaker = speakerOf(e);
  if (e.anythingTaken === 'no')
    return [
      speaker ? `${speaker} reported that ${nothing} ${where(place)}` : `Nothing was reported taken ${where(place)}`,
    ];
  const what = listed(items.map(itemWords));
  const verb = wasOrWere(items);
  return [
    speaker
      ? `${speaker} reported that ${what} ${verb} taken ${where(place)}`
      : `${upperFirst(what)} ${verb} reported taken ${where(place)}`,
  ];
}

/** The loss, with two or more valued items, and what was answered to "Do we know who did it?". */
function lossAndSuspect(e: SentenceEntries): string[] {
  const sentences: string[] = [];
  const total = totalLoss(e.anythingTaken === 'yes' ? e.items : []);
  if (total) sentences.push(`The loss was estimated at ${total}.`);
  return [...sentences, ...suspectSentences(e)];
}

/** What was answered to "Do we know who did it?", and nothing when it was not (E18, rule 4). */
function suspectSentences(e: SentenceEntries): string[] {
  const sentences: string[] = [];
  if (e.whoDidIt === 'nobody') sentences.push('No suspect was seen.');
  else if (e.whoDidIt === 'seen') sentences.push('A person who was not identified was seen.');
  else if (e.whoDidIt === 'known') {
    const named = e.suspects.filter((s) => !s.unidentified);
    if (named.some((s) => s.withheld)) sentences.push('A suspect was named.');
    else if (named.length === 1) sentences.push(`${named[0]?.label} was named as the suspect.`);
    else if (named.length > 1) sentences.push(`${listed(named.map((s) => s.label))} were named as suspects.`);
  }
  return sentences;
}

/**
 * A theft's sentences, in order. "Between" with both times and "on" with the first alone. With nothing got away with, the first
 * says only that nothing was taken: how far they got, and any force, is the officer's to say.
 */
export function theftSentences(e: SentenceEntries): string[] {
  const when = whenWords(e);
  return [...takenSentence(e, when && ((place) => `from ${place} ${when}.`)), ...lossAndSuspect(e)];
}

/**
 * An assault's sentences, in order: that one was reported, where and when; then who was named as the victim and who as the
 * suspect, once both were entered. Nothing of what was done, said or suffered, of how they know one another, or of family
 * violence: those are the officer's own words, and the narrative hint asks for them.
 */
export function assaultSentences(e: SentenceEntries): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const when = whenWords(e);
  const where = place && when && `at ${place} ${when}`;
  const speaker = speakerOf(e);
  const first = where
    ? [speaker ? `${speaker} reported an assault ${where}.` : `An assault ${where} was reported.`]
    : [];
  return [...first, ...(namedSentence(e) ?? suspectSentences(e))];
}

/** Who was named as the victim and who as the suspect; undefined until both were. Somebody withheld is said by the role alone. */
function namedSentence(e: SentenceEntries): string[] | undefined {
  const victims = e.victims.filter((v) => !v.unidentified);
  const suspects = e.whoDidIt === 'known' ? e.suspects.filter((s) => !s.unidentified) : [];
  if (victims.length === 0 || suspects.length === 0) return undefined;
  const names = (people: readonly SentencePerson[]) =>
    people.some((p) => p.withheld) ? undefined : listed(people.map((p) => p.label));
  const [who, by] = [names(victims), names(suspects)];
  const suspected = suspects.length > 1 ? 'suspects' : 'suspect';
  const victimsAre = `${who} ${victims.length > 1 ? 'were named as the victims' : 'was named as the victim'}`;
  if (who && by) return [`${victimsAre} and ${by} as the ${suspected}.`];
  const someSuspect = suspects.length > 1 ? 'suspects were' : 'a suspect was';
  if (who) return [`${victimsAre}, and ${someSuspect} named.`];
  if (by) {
    const someVictim = victims.length > 1 ? 'Victims were' : 'A victim was';
    return [`${someVictim} named, and ${by} ${suspects.length > 1 ? 'were' : 'was'} named as the ${suspected}.`];
  }
  const some = victims.length > 1 ? 'Victims' : 'A victim';
  return [`${some} and ${suspects.length > 1 ? 'suspects' : 'a suspect'} were named.`];
}

/**
 * A burglary's sentences, in order: that the place was entered, or that someone tried to; how, once it was answered of one they
 * got into; and what was taken, or that nothing was. How far an attempt got is the officer's to say.
 */
export function burglarySentences(e: SentenceEntries): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const when = whenWords(e);
  const speaker = speakerOf(e);
  if (!e.gotIn || !place || !when) return suspectSentences(e);
  if (e.gotIn === 'no')
    return [
      speaker
        ? `${speaker} reported that someone tried to enter ${place} ${when}.`
        : `An attempt to enter ${place} ${when} was reported.`,
      ...suspectSentences(e),
    ];
  const how =
    e.methodOfEntry === entryCodes.force
      ? ['Entry was forced.']
      : e.methodOfEntry === entryCodes.noForce
        ? ['Entry was not forced.']
        : [];
  const taken =
    e.anythingTaken === 'no'
      ? ['Nothing was reported taken.']
      : e.anythingTaken === 'yes' && e.items.length > 0
        ? [`${upperFirst(listed(e.items.map(itemWords)))} ${wasOrWere(e.items)} reported taken.`]
        : [];
  return [
    speaker
      ? `${speaker} reported that ${place} was entered ${when}.`
      : `${upperFirst(place)} was reported entered ${when}.`,
    ...how,
    ...taken,
    ...suspectSentences(e),
  ];
}

/** Vandalism's sentences, in order: what was damaged, where and when; and the cost, once every item has one. */
export function vandalismSentences(e: SentenceEntries): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const when = whenWords(e);
  const speaker = speakerOf(e);
  if (e.items.length === 0 || !place || !when) return suspectSentences(e);
  const what = listed(e.items.map(itemWords));
  const verb = wasOrWere(e.items);
  const values = valuesOf(e.items);
  return [
    speaker
      ? `${speaker} reported that ${what} at ${place} ${verb} damaged ${when}.`
      : `${upperFirst(what)} at ${place} ${verb} reported damaged ${when}.`,
    // A sum without the item nobody has priced would read as the whole cost.
    ...(values.length === e.items.length ? [`The cost was estimated at ${written(values)}.`] : []),
    ...suspectSentences(e),
  ];
}

/**
 * A fraud's sentences, in order: what was lost, its value where it is one thing, how, and when; the loss, with two or more valued
 * items; and when it was found out. With nothing got, that someone tried. No account and no card is said but as the kind of item it is.
 */
export function fraudSentences(e: SentenceEntries): string[] {
  const how = e.kindOfFraud ? fraudWords[e.kindOfFraud] : '';
  const when = e.from ? `on ${e.from}` : '';
  const found = e.from && e.to ? [`It was found out on ${e.to}.`] : [];
  const speaker = speakerOf(e);
  const items = e.anythingTaken === 'yes' ? e.items : [];
  if (!how || !when || (e.anythingTaken !== 'no' && items.length === 0)) return suspectSentences(e);
  if (e.anythingTaken === 'no')
    return [
      speaker
        ? `${speaker} reported that someone tried to get something ${how} ${when}.`
        : `An attempt to get something ${how} ${when} was reported.`,
      ...found,
      ...suspectSentences(e),
    ];
  const values = valuesOf(items);
  const what = `${listed(items.map(itemWords))}${items.length === 1 && values.length === 1 ? `, ${written(values)},` : ''}`;
  const verb = wasOrWere(items);
  return [
    speaker
      ? `${speaker} reported that ${what} ${verb} taken ${how} ${when}.`
      : `${upperFirst(what)} ${verb} reported taken ${how} ${when}.`,
    ...found,
    ...lossAndSuspect(e),
  ];
}

/** A vehicle by its year, colour, make and model, or by its kind alone: "a 2019 blue Toyota Camry", "an automobile". */
export function vehicleInWords(v: VehicleWords): string {
  const named = [v.color.toLowerCase(), v.make, v.model].map((p) => p.trim()).filter(Boolean);
  const kind = v.kind.trim().toLowerCase();
  const all = [v.year.trim(), ...named].filter(Boolean);
  // A year or a colour alone does not say what it is.
  if (v.make.trim() || v.model.trim()) return withArticle(all.join(' '));
  const words = [...all, kind === '' || kind === 'other' ? 'vehicle' : kind].join(' ');
  // Equipment is not counted: "a piece of farm equipment".
  return withArticle(kind.endsWith('equipment') ? `piece of ${words}` : words);
}

/**
 * A stolen vehicle's sentences, in order: that it was taken, or that someone tried to take it, from where and when; and where and on
 * what day it was found. Never its plate or its VIN, and nothing of any file it was or was not entered in.
 */
export function stolenVehicleSentences(e: SentenceEntries): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const when = whenWords(e);
  if (!e.vehicle || !e.tookVehicle || !place || !when) return suspectSentences(e);
  const what = vehicleInWords(e.vehicle);
  const speaker = speakerOf(e);
  if (e.tookVehicle === 'no')
    return [
      speaker
        ? `${speaker} reported that someone tried to take ${what} from ${place} ${when}.`
        : `An attempt to take ${what} from ${place} ${when} was reported.`,
      ...suspectSentences(e),
    ];
  const foundAt = e.foundAt?.withheld ? undefined : e.foundAt?.line.trim();
  return [
    speaker
      ? `${speaker} reported that ${what} was taken from ${place} ${when}.`
      : `${upperFirst(what)} was reported taken from ${place} ${when}.`,
    ...(e.foundOn ? [`It was found${foundAt ? ` at ${foundAt}` : ''} on ${e.foundOn}.`] : []),
    ...suspectSentences(e),
  ];
}

/**
 * The sentences of drugs or a weapon found, in order: the drugs and their equipment, with whom, where and when; then the weapons. Who had
 * them is said by name only where the officer said so and one or more are named; the place and the time once. Nothing of what it was
 * for, whose it was or how it was found: those are the officer's own words.
 */
export function foundSentences(e: SentenceEntries): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const when = whenWords(e);
  const found = e.found ?? [];
  if (found.length === 0 || !place || !when) return suspectSentences(e);
  const weapons = found.flatMap((f) => (f.kind === 'weapon' ? [f] : []));
  const drugs = found.flatMap((f) => (f.kind === 'drug' ? [f] : []));
  const hasEquipment = found.some((f) => f.kind === 'equipment');
  const named = e.whoDidIt === 'known' ? e.suspects.filter((s) => !s.unidentified) : [];
  const who =
    named.length === 0
      ? ''
      : ` with ${named.some((s) => s.withheld) ? (named.length > 1 ? 'the suspects' : 'the suspect') : listed(named.map((s) => s.label))}`;
  const sentence = (what: readonly string[], several: boolean, where: string) =>
    `${upperFirst(listed(what))} ${what.length > 1 || several ? 'were' : 'was'} found${who}${where}.`;
  const at = ` at ${place} ${when}`;
  // A drug listed twice with no amount yet is said once; two amounts of one drug are two things.
  const drugWords = drugs.map(drugInWords).filter((words, i, all) => isMeasured(drugs[i]) || all.indexOf(words) === i);
  const first = [...drugWords, ...(hasEquipment ? ['drug equipment'] : [])];
  // Two that read alike are counted: "2 handguns", not "a handgun and a handgun".
  const alike = new Map<string, { code: string; named: string; count: number }>();
  for (const w of weapons) {
    const named_ = [w.make, w.model]
      .map((p) => p.trim())
      .filter(Boolean)
      .join(' ');
    const key = `${weaponWords(w.code)}|${named_}`;
    alike.set(key, { code: w.code, named: named_, count: (alike.get(key)?.count ?? 0) + 1 });
  }
  const second = [...alike.values()].map(({ code, named: name, count }) => {
    const kind = weaponWords(code, count > 1);
    const said = name ? `${name} (${kind})` : kind;
    return count > 1 ? `${count} ${said}` : withArticle(said);
  });
  const severalOfOne = [...alike.values()].some((w) => w.count > 1);
  return [
    ...(first.length > 0 ? [sentence(first, drugs.some(isSeveral), at)] : []),
    ...(second.length > 0 ? [sentence(second, severalOfOne, first.length > 0 ? '' : at)] : []),
    // Who had it is said above; "named as the suspect" would say it twice.
    ...(named.length > 0 ? [] : suspectSentences(e)),
  ];
}

/**
 * A missing person's sentences, in order: that they were reported missing, and where and when they were last seen. Never that anybody
 * was entered in the state or national files, nor why they are gone.
 */
export function missingPersonSentences(e: SentenceEntries): string[] {
  const missing = e.missing ?? [];
  if (missing.length === 0) return [];
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const several = missing.length > 1;
  // One of them withheld from this user, or not identified, and none is named.
  const names = missing.some((m) => m.withheld || m.unidentified) ? '' : listed(missing.map((m) => m.label));
  const who = names || (several ? 'people' : 'a person');
  const them = names || (several ? 'the missing people' : 'the missing person');
  const verb = several ? 'were' : 'was';
  const speaker = speakerOf(e);
  return [
    speaker ? `${speaker} reported ${who} missing.` : `${upperFirst(who)} ${verb} reported missing.`,
    ...(place && e.from ? [`${upperFirst(them)} ${verb} last seen at ${place} on ${e.from}.`] : []),
  ];
}

/** The sentence of found property: what was found, where and when. Whoever reported it says so; how it reached the officer is theirs to write. */
export function foundPropertySentences(e: SentenceEntries): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const when = whenWords(e);
  if (e.items.length === 0 || !place || !when) return [];
  const what = listed(e.items.map(itemWords));
  const found = `${what} ${wasOrWere(e.items)} found at ${place} ${when}.`;
  const speaker = speakerOf(e);
  return [speaker ? `${speaker} reported that ${found}` : upperFirst(found)];
}

/**
 * The sentence of a welfare check, once somebody asked for one: on whom, only where one person holds the role, since a second may be
 * somebody the officer spoke to. How it ended is the officer's to say.
 */
export function welfareCheckSentences(e: SentenceEntries): string[] {
  const place = e.place?.withheld ? 'the location' : e.place?.line.trim();
  const speaker = speakerOf(e);
  if (!speaker || !place) return [];
  const [checked, another] = e.involved ?? [];
  const named = checked && !another && !checked.withheld && !checked.unidentified ? checked.label : undefined;
  return [`${speaker} asked for a ${named ? `check on ${named}` : 'welfare check'} at ${place}.`];
}

/** The sentences of the patterns of no crime. Information has none: its description is the officer's own first sentence. */
export const noCrimeSentences: Record<NoCrime, (e: SentenceEntries) => string[]> = {
  MissingPerson: missingPersonSentences,
  FoundProperty: foundPropertySentences,
  WelfareCheck: welfareCheckSentences,
};

/** Each pattern's sentences. */
export const crimeSentences: Record<Crime, (e: SentenceEntries) => string[]> = {
  VehicleBurglary: vehicleBurglarySentences,
  Theft: theftSentences,
  Assault: assaultSentences,
  Vandalism: vandalismSentences,
  Burglary: burglarySentences,
  Fraud: fraudSentences,
  StolenVehicle: stolenVehicleSentences,
  DrugsOrWeapon: foundSentences,
};

/** The sentences as the narrative box holds them: one paragraph. */
export const sentencesText = (sentences: readonly string[]) => sentences.join(' ');
