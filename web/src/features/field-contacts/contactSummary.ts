// The words of the field contact's header (roadmap 4.13, D1 and D2): the kind and what came of a stop, then the person, the
// reason, when and where. A pure function over the contact the server already gave this user, in the words of the parts
// below: what they say is withheld is said to be withheld here, never left out and never "none".
import type { SummaryCell } from '../../components/RecordSummary';
import { areaLine } from '../../api/areaText';
import { firstLine } from '../../components/summaryCells';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { FieldContact, FieldContactOptions } from './api';
import { vehicleWords } from './fieldContactForm';
import { kindLabel, personText, reasonText, roleLabel, shownInPart, vehicleNotShown } from './labels';

const more = (count: number) => (count > 1 ? ` + ${count - 1} more` : '');

function headlineOf(c: FieldContact, options: FieldContactOptions): string {
  const kind = kindLabel(c.kind);
  // The stop's data, as its part shows it: where the agency's state asks for it.
  const result = c.kind === 'MotorVehicleStop' && options.stopData ? c.stopData?.answers.result : undefined;
  if (!result) return kind;
  return `${kind}: ${options.stopData?.results.find((r) => r.code === result)?.label ?? result}`;
}

function whoCell({ persons }: FieldContact, options: FieldContactOptions): SummaryCell {
  const [first] = persons;
  if (!first) return { label: 'Who', lines: ['Nobody was spoken to or identified.'], muted: true };
  return {
    label: 'Who',
    lines: [`${personText(first)}${more(persons.length)}`],
    notes: [roleLabel(options, first.role)],
  };
}

function vehicleNotes({ vehicles }: FieldContact): string[] {
  const [first] = vehicles;
  if (!first) return [];
  const { label, plate } = vehicleWords(first);
  // One known by its description only is told by that, as its part tells it.
  const known = [label, plate].filter(Boolean).join(' · ');
  return [
    `${known || firstLine(first.description ?? '')}${more(vehicles.length)}`,
    ...(first.vehicleWithheld ? [vehicleNotShown] : []),
    ...(!known && first.descriptionWithheld ? [shownInPart] : []),
  ];
}

/** "1 hour 20 minutes", to the minute. */
function lasted(from: string, to: string): string {
  const minutes = Math.floor((utcInstant(to) - utcInstant(from)) / 60_000);
  if (minutes < 1) return 'less than a minute';
  const of = (n: number, unit: string) => (n > 0 ? `${n} ${unit}${n === 1 ? '' : 's'}` : '');
  return [of(Math.floor(minutes / 60), 'hour'), of(minutes % 60, 'minute')].filter(Boolean).join(' ');
}

export function contactSummary(contact: FieldContact, options: FieldContactOptions, timeDisplayFormat: string) {
  const reason = reasonText(contact, options);
  const where = contact.locationHidden ? undefined : (contact.place ?? undefined);
  const cells: SummaryCell[] = [
    whoCell(contact, options),
    { label: 'What', lines: [reason ?? 'No reason given'], muted: !reason, notes: vehicleNotes(contact) },
    {
      label: 'When',
      // On the contact's own clock, whatever the agency's zone is now.
      lines: [formatInstant(utcInstant(contact.contactedAt), contact.timeZoneId, timeDisplayFormat)],
      notes: [contact.endedAt ? `Lasted ${lasted(contact.contactedAt, contact.endedAt)}` : 'No end time given'],
    },
    {
      label: 'Where',
      lines: [where ?? (contact.locationHidden ? 'Not shown to you' : 'No location chosen')],
      muted: !where,
      notes: [contact.locationDetail, where && areaLine(contact.areas)].filter((note): note is string => Boolean(note)),
    },
  ];
  return { headline: headlineOf(contact, options), cells };
}
