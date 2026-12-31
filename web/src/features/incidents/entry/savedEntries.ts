// The entries the sentences are made from, read from a saved draft (roadmap 4.13, entry by type, E18, rule 7): "Start from
// the entries" on a draft's first narrative makes the same sentences the entry page made (sentences.ts), from what the
// report holds now. What the page was told and the report does not hold is left unsaid, so a sentence never says more than
// the report: "nothing was taken" only where every offense says None, "no suspect was seen" only beside the unknown offender.
import { toLocalInput, utcInstant } from '../../../time/zonedTime';
import type { Location } from '../../../api/lookups';
import type { ReportProperty } from '../../property/api';
import type { Incident } from '../api';
import type { IncidentNibrs } from '../nibrs/api';
import type { ReportPerson } from '../people';
import { entryCodes } from './burglary';
import {
  codes,
  isMotorVehicle,
  isPatternOffense,
  itemGoesWith,
  itemOffenses,
  type Crime,
  type WhoDidIt,
} from './fills';
import { makeName, vehicleTypeLabel } from '../../vehicles/display';
import { foundDescriptions, foundRoleValues, weaponsFound, type FoundWords } from './found';
import { kindOfFraudOffense } from './fraud';
import { isOtherVehicle, kindOfDescription } from './stolenVehicle';
import { checkedOnRole, foundItemRole, missingRoleValues, type NoCrime } from './noCrime';
import {
  crimeSentences,
  noCrimeSentences,
  sentencesText,
  writtenDate,
  writtenPlace,
  writtenTime,
  type SentencePerson,
} from './sentences';
import { writtenName } from './startRequest';

export interface SavedDraft {
  incident: Pick<Incident, 'occurredOn' | 'occurredTo'>;
  persons: readonly ReportPerson[];
  property: readonly ReportProperty[];
  nibrs: Pick<IncidentNibrs, 'offenses' | 'offenders'>;
  place: Location | undefined;
}

/** The values of the property roles Stolen and Damaged, as the state counts them (types of loss 7 and 4). */
const stolenRole = '7';
const damagedRole = '4';
/** And of Recovered (5). */
const recoveredRole = '5';

/**
 * A saved item's make, model and color in words. A copy of a vehicle record holds codes ("TOYT", "BLU"), so its words are the
 * ones the server sends with it, and a code nothing names is left out. A motor vehicle's item sent without them has none.
 */
const itemDescribed = (i: ReportProperty) => {
  if (i.itemWithheld) return { make: '', model: '', color: '' };
  const words = i.vehicleWords;
  if (!words) return { make: i.make ?? '', model: i.model ?? '', color: i.color ?? '' };
  return { make: makeName(words.make ?? ''), model: i.model ?? '', color: (words.color ?? '').toLowerCase() };
};

/** A saved item as a sentence says it, field by field: a serial number is on the report and never in a sentence (E18, rule 5). */
const savedItem = (i: ReportProperty) => ({
  kind: i.propertyDescriptionLabel,
  code: i.propertyDescriptionCode,
  ...itemDescribed(i),
  value: i.isValueUnknown || i.value === null ? '' : String(i.value),
});

/** A saved item as a vehicle: of a motor vehicle's item with no words from the server, only its kind is said. */
const itemAsVehicle = (i: ReportProperty) => {
  const noWords = !i.vehicleWords && isMotorVehicle(i.propertyDescriptionCode);
  // The kind in the vehicle list's words, one of them: the state's list words a class ("Automobiles"), and its 24 is any other motor
  // vehicle, not a motorcycle alone.
  const kind = i.propertyDescriptionCode === '24' ? '' : kindOfDescription(i.propertyDescriptionCode);
  return {
    year: '',
    ...(noWords ? { make: '', model: '', color: '' } : itemDescribed(i)),
    kind: kind ? vehicleTypeLabel(kind) : '',
  };
};

/**
 * A person as a sentence names them: by the pseudonym on file for them, whoever reads, since a narrative leaves the agency;
 * by their role where the name is withheld, or where the report holds no copy of it (never by a record number); else first
 * name first, from the parts the report holds.
 */
export function savedPerson(p: ReportPerson): SentencePerson {
  if (p.pseudonym) return { label: p.pseudonym };
  const unidentified = p.snapshot?.isUnidentified === true;
  if (p.nameWithheld || unidentified || !p.snapshot) return { label: '', withheld: true, unidentified };
  const { displayName, firstName, middleName, lastOrBusinessName } = p.snapshot;
  return {
    label: writtenName({
      label: displayName,
      nameId: p.nameId,
      filed: { firstName: firstName ?? '', middleName: middleName ?? '', lastName: lastOrBusinessName ?? '' },
      fresh: undefined,
      unidentified: undefined,
    }),
  };
}

/**
 * What a draft holds as found: each seized drug with its amount, seized drug equipment, and the weapons its 520 names. The state's
 * answer says what kind each weapon is, which the item, "Firearms", does not; how many there are of a kind, the items in evidence say
 * where no other kind of the answer has their description.
 */
const foundOf = (property: readonly ReportProperty[], offenses: IncidentNibrs['offenses']): FoundWords[] => {
  const seized = property.filter((i) => i.roleValue === foundRoleValues.seized);
  const weapons = offenses.filter((o) => o.offenseCode === '520').flatMap((o) => o.details.weapons ?? []);
  const itemOf = (code: string) => weaponsFound.find((w) => w.code === code)?.description;
  const countOf = (code: string) =>
    weapons.filter((w) => itemOf(w.code) === itemOf(code)).length > 1
      ? 1
      : property.filter((i) => i.roleValue === foundRoleValues.evidence && i.propertyDescriptionCode === itemOf(code))
          .length || 1;
  return [
    ...seized
      .filter((i) => i.propertyDescriptionCode === foundDescriptions.drug)
      .flatMap((i) => i.drugLines)
      .map((l) => ({
        kind: 'drug' as const,
        typeCode: l.drugTypeCode,
        measurementCode: l.measurementCode,
        amount: l.quantity === null ? '' : String(l.quantity),
      })),
    ...(seized.some((i) => i.propertyDescriptionCode === foundDescriptions.equipment)
      ? [{ kind: 'equipment' as const }]
      : []),
    ...weapons.flatMap((w) =>
      Array.from({ length: countOf(w.code) }, () => ({ kind: 'weapon' as const, code: w.code, make: '', model: '' })),
    ),
  ];
};

/** The sentences of a pattern of no crime from a saved draft, or '' where it holds nothing to say. */
export function savedNoCrimeSentences(noCrime: NoCrime, draft: SavedDraft, zone: string, clock: string | undefined) {
  const { incident, place } = draft;
  const inRole = (...values: string[]) => {
    // Somebody in two of the roles is one person.
    const held = draft.persons.filter((p) => values.includes(p.roleValue ?? ''));
    return held
      .filter((p, at) => !p.nameId || held.findIndex((other) => other.nameId === p.nameId) === at)
      .map(savedPerson);
  };
  const time = (utc: string | null | undefined) => (utc ? writtenTime(toLocalInput(utcInstant(utc), zone), clock) : '');
  return sentencesText(
    noCrimeSentences[noCrime]({
      reportedBy: inRole('ReportingParty')[0],
      victims: [],
      suspects: [],
      missing: inRole(...missingRoleValues),
      involved: inRole(checkedOnRole),
      place: place ? writtenPlace(place) : undefined,
      from: time(incident.occurredOn),
      to: time(incident.occurredTo),
      anythingTaken: '',
      items: draft.property.filter((i) => i.roleValue === foundItemRole).map(savedItem),
      whoDidIt: '',
    }),
  );
}

/** A crime pattern's sentences from a saved draft, or '' where it holds nothing to say. */
export function savedSentences(crime: Crime, draft: SavedDraft, zone: string, clock: string | undefined): string {
  const { incident, nibrs, place } = draft;
  const inRole = (value: string) => draft.persons.filter((p) => p.roleValue === value);
  const time = (utc: string | null | undefined) => (utc ? writtenTime(toLocalInput(utcInstant(utc), zone), clock) : '');
  const role = crime === 'Vandalism' ? damagedRole : stolenRole;
  // The kinds of item the pattern's offenses take; of a theft, whatever its kind, those of any theft.
  const takes = itemOffenses(crime, []);
  const items = draft.property.filter((i) => i.roleValue === role && itemGoesWith(i.propertyDescriptionCode, takes));
  const thefts = nibrs.offenses.filter((o) => isPatternOffense(o.offenseCode, crime));
  const nothingTaken = thefts.length > 0 && thefts.every((o) => o.propertyLoss === codes.lossNone);
  // The first of them that is a vehicle; and the same item in the role of a recovered one, which says the day but not where it stood.
  const vehicle =
    crime === 'StolenVehicle'
      ? draft.property.find(
          (i) =>
            i.roleValue === stolenRole &&
            (isMotorVehicle(i.propertyDescriptionCode) || isOtherVehicle(i.propertyDescriptionCode)),
        )
      : undefined;
  const found = draft.property.find(
    (i) => vehicle && i.roleValue === recoveredRole && i.propertyItemId === vehicle.propertyItemId,
  );
  const [burglary] = crime === 'Burglary' ? thefts : [];
  const outcome = burglary?.details.attemptedCompleted;
  const method = burglary?.details.methodOfEntry;
  const suspects = inRole('Suspect').map(savedPerson);
  const unknown = nibrs.offenders.some((o) => o.isUnknown);
  // Nobody seen and a suspect on the report say two things: nothing is said of it.
  const whoDidIt: WhoDidIt =
    suspects.length === 0
      ? unknown
        ? 'nobody'
        : ''
      : unknown
        ? ''
        : suspects.every((s) => s.unidentified)
          ? 'seen'
          : 'known';
  return sentencesText(
    crimeSentences[crime]({
      reportedBy: inRole('ReportingParty').map(savedPerson)[0],
      victims: inRole('Victim').map(savedPerson),
      suspects,
      place: place ? writtenPlace(place) : undefined,
      from: time(incident.occurredOn),
      to: time(incident.occurredTo),
      anythingTaken: items.length > 0 ? 'yes' : nothingTaken ? 'no' : '',
      items: items.map(savedItem),
      whoDidIt,
      gotIn: outcome === codes.completed ? 'yes' : outcome === codes.attempted ? 'no' : '',
      found: crime === 'DrugsOrWeapon' ? foundOf(draft.property, nibrs.offenses) : [],
      kindOfFraud: crime === 'Fraud' ? kindOfFraudOffense(thefts[0]?.offenseCode ?? '') : '',
      vehicle: vehicle && itemAsVehicle(vehicle),
      // An attempt has no item, and what they tried to take is on the report in a role: its sentence is the officer's to write.
      tookVehicle: vehicle ? 'yes' : '',
      foundOn: writtenDate(found?.involvedOn ?? ''),
      methodOfEntry: method === entryCodes.force || method === entryCodes.noForce ? method : '',
    }),
  );
}
