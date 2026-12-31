// What an untouched filled-in answer of a draft should be after a later entry (roadmap 4.13, entry by type, E13), by the same
// rules as the entry page's (fills.ts), read from the saved report. The page asks the server to set each one, and the
// server changes an answer only while nobody has chosen it (POST /incidents/{id}/filled-answers/follow), so nothing here has
// to know what the officer answered. A rule speaks only where the report says what the answer rests on: where it no longer
// does (the last item taken off again), the answer stays, marked to check, and the NIBRS check asks.
import type { components } from '../../../api/schema.gen';
import { meaningOf } from '../nibrs/forms';
import type { IncidentNibrs, NibrsCodeLists } from '../nibrs/api';
import { codes, isMotorVehicle, isPatternOffense, isTheft, itemGoesWith, usedComputer, usedDrugs } from './fills';
import { vehicleTheft } from './stolenVehicle';

export type AnswerToFollow = components['schemas']['FilledAnswerToFollow'];
export type FollowedAnswer = components['schemas']['FilledAnswerFollowedDto'];

/** The kind of the report's place (data element 9), as the location's record holds it now. */
export interface PlaceOfReport {
  premiseType: string | undefined;
  /** Where saves moved the report: the kinds of the places it had before, since its answers were last in step. */
  kindsBefore?: readonly string[] | undefined;
}

/** What an offense asks (`GET /nibrs/code-lists`), as far as a rule here reads it. */
export type OffenseRules = readonly Pick<NibrsCodeLists['offenses'][number], 'code' | 'usesInjury'>[];

/** A property segment's type of loss 7, Stolen: items somebody took. */
const stolenLoss = '7';
/** Robbery: what it took says no more than a theft's about how anybody got into a building. */
const robbery = '120';

/** The offenses a page puts on together, with one victim for all: the two of a theft from a car, and those of what was found. */
const putTogether = ['VehicleBurglary', 'DrugsOrWeapon'] as const;

/** Whether an offense of the report says that they used the drugs: it is so of them on every offense of it. */
const saysUsedDrugs = (nibrs: Pick<IncidentNibrs, 'offenses'>) =>
  nibrs.offenses.some((o) => usedDrugs(o.offenseCode, o.details.criminalActivities));

const isFraud = (offenseCode: string) => isPatternOffense(offenseCode, 'Fraud');

/** The offenses that turn from attempted to completed by an item on the report as taken. */
const takesItems = (offenseCode: string) =>
  isTheft(offenseCode) || offenseCode === codes.burglary || offenseCode === vehicleTheft || isFraud(offenseCode);

/**
 * Whether the report lists an item taken that this offense can hold. A stolen vehicle is no theft's (error 390); it is a
 * burglary's, unless the report has a vehicle theft (240) beside it, whose vehicle it then is. So with any item beside a
 * theft that can hold it, or beside a robbery, which can hold them all, a carjacked vehicle among them: something taken from
 * the yard does not say that they got into the house. And so with a fraud, beside a burglary
 * too: a card stolen with a purse, or from a house, does not say that it was used. A vehicle theft takes a motor vehicle and nothing
 * else, and none beside a robbery.
 */
const itemsTaken = (nibrs: IncidentNibrs, offenseCode: string) =>
  (nibrs.property?.segments ?? []).some(
    (s) =>
      s.lossType === stolenLoss &&
      s.descriptions.some((d) =>
        offenseCode === vehicleTheft
          ? isMotorVehicle(d.code) && !nibrs.offenses.some((o) => o.offenseCode === robbery)
          : itemGoesWith(d.code, isTheft(offenseCode) ? [] : [offenseCode]) &&
            !(isMotorVehicle(d.code) && nibrs.offenses.some((o) => o.offenseCode === vehicleTheft)) &&
            !(
              (offenseCode === codes.burglary || isFraud(offenseCode)) &&
              nibrs.offenses.some(
                (o) =>
                  o.offenseCode === robbery ||
                  ((isTheft(o.offenseCode) || (isFraud(offenseCode) && o.offenseCode === codes.burglary)) &&
                    itemGoesWith(d.code, [o.offenseCode])),
              )
            ),
      ),
  );

const same = (one: string | null, other: string | null) =>
  one === other ||
  (one !== null && other !== null && one.split(',').sort().join(',') === other.split(',').sort().join(','));

/**
 * The untouched filled-in answers of a draft that no longer say what the report does, each with what it should be. `rules`:
 * read where an injury is listed; without them it stays.
 */
export function answersToFollow(
  nibrs: IncidentNibrs,
  place: PlaceOfReport,
  rules: OffenseRules = [],
): AnswerToFollow[] {
  const listed = nibrs.filledAnswers?.answers ?? [];
  const reported = nibrs.offenses.map((o) => o.offenseCode);
  const wanted: AnswerToFollow[] = [];
  const follow = (answer: string, entryId: string | null, now: string | null, value: string | null) => {
    if (!same(now, value)) wanted.push({ answer, entryId, value });
  };

  for (const { answer, entryId } of listed) {
    if (answer === '2A') {
      // The cargo answer goes with the last offense that asks it.
      if (nibrs.administrative.cargoTheft !== null && !nibrs.administrative.usesCargoTheft)
        follow(answer, null, 'N', null);
      continue;
    }
    const offense = nibrs.offenses.find((o) => o.id === entryId);
    const victim = nibrs.victims.find((v) => v.id === entryId);
    if (offense && entryId) {
      const now = offense.details;
      const taken = takesItems(offense.offenseCode) && itemsTaken(nibrs, offense.offenseCode);
      if (answer === '7' && taken) follow(answer, entryId, now.attemptedCompleted ?? null, codes.completed);
      if (answer === '14' && taken) follow(answer, entryId, offense.propertyLoss ?? null, null);
      // "Not suspected of using" is a usual answer only while nobody saw anyone (E16), no phone or computer was the means and nobody is
      // said to have used the drugs: else it is asked.
      if (
        answer === '8' &&
        (!nibrs.offenders.some((o) => o.isUnknown) ||
          usedComputer(offense.offenseCode, now.locationType) ||
          saysUsedDrugs(nibrs))
      )
        follow(answer, entryId, (now.offenderSuspectedOfUsing ?? []).join(',') || null, null);
      if (answer === '9') {
        const kind = now.locationType ?? null;
        // "Online" is how it was done, and not the report's place: no place takes it over.
        if (kind === codes.cyberspace) continue;
        if (place.premiseType) follow(answer, entryId, kind, place.premiseType);
        // It came from a place the report had before. One the officer gave as "Kind of place" is the report's and stays.
        else if (kind && place.kindsBefore?.includes(kind)) follow(answer, entryId, kind, null);
      }
    }
    if (victim && entryId && answer === '24') {
      // As on the entry page: a victim of this theft is the victim of both its offenses, and society of all that was found.
      const now = victim.details.offenseCodes ?? [];
      const pattern = putTogether.find(
        (crime) =>
          now.some((code) => isPatternOffense(code, crime)) &&
          // Nobody but society is the victim of what was found (error 465).
          (crime !== 'DrugsOrWeapon' || victim.details.victimType === codes.society),
      );
      if (pattern) {
        const missing = reported.filter((code) => isPatternOffense(code, pattern) && !now.includes(code));
        follow(answer, entryId, now.join(','), [...now, ...missing].join(','));
      }
    }
    if (victim && entryId && answer === '33') {
      // The injury goes with the victim's last offense that asks it. While they are connected to none it stays: the offense
      // may be on its way, a robbery for the officer to choose among them.
      const connected = victim.details.offenseCodes ?? [];
      if (connected.length > 0 && connected.every((code) => rules.find((r) => r.code === code)?.usesInjury === false))
        follow(answer, entryId, (victim.details.injuries ?? []).join(',') || null, null);
    }
  }
  return wanted;
}

/** What a follow changed, in a sentence for the officer ("Updated after your change: attempted is now completed."), or none. */
export function followedText(
  answers: readonly FollowedAnswer[],
  before: IncidentNibrs,
  lists: NibrsCodeLists,
): string | undefined {
  const says = answers
    .filter((a) => a.outcome === 'Followed')
    .map((a) => {
      const offense = before.offenses.find((o) => o.id === a.entryId);
      switch (a.answer) {
        case '7':
          return `${meaningOf(lists.attemptedCompleted, offense?.details.attemptedCompleted).toLowerCase() || 'attempted or completed'} is now ${meaningOf(lists.attemptedCompleted, a.value).toLowerCase()}`;
        case '8':
          return offense && usedComputer(offense.offenseCode, offense.details.locationType)
            ? 'what the offender is suspected of using is no longer answered, since a phone or computer was used to do it'
            : saysUsedDrugs(before)
              ? 'what the offender is suspected of using is no longer answered, since the report says that they used the drugs'
              : 'what the offender is suspected of using is no longer answered, since the report no longer says that nobody was seen';
        case '9':
          return a.value
            ? `the kind of place is now ${meaningOf(lists.locationType, a.value)}`
            : 'the kind of place is no longer answered, since it was that of the place the report had before';
        case '14':
          return 'the property answer "None" is taken off';
        case '24': {
          const victim = before.victims.find((v) => v.id === a.entryId);
          return `victim ${victim?.sequenceLabel ?? ''} is now connected to ${(a.value ?? '').split(',').join(' and ')}`;
        }
        case '33':
          return `the injury of victim ${before.victims.find((v) => v.id === a.entryId)?.sequenceLabel ?? ''} is no longer answered, since no offense they are connected to asks it`;
        case '2A':
          return 'cargo theft is no longer answered, since no offense asks it';
        default:
          return undefined;
      }
    })
    .filter((said) => said !== undefined);
  const once = [...new Set(says)];
  return once.length > 0 ? `Updated after your change: ${once.join('; ')}.` : undefined;
}
