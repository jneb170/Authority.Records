// The report's own people, offered first where a NIBRS victim or offender is linked to a person (usability backlog item
// 6, "Add from people"): the People section's entries, and for an offender the people the linked arrests and citations
// name, each a one-press choice above the name index search. Only someone the server would link is offered: a person
// whose name the user may see (a victim with a pseudonym hidden from them has no name id), whose name record their
// index still finds (not deleted; for an arrest's or a citation's person, `nameNotInIndex`), and who is a person, not a
// business (only a person victim type, or an offender, is linked to a name). Someone already linked to another victim
// (or offender) is left out, as the server refuses a second link (duplicate-name).
import { personName, roleText, type ReportPersons } from '../people';
import type { IncidentNibrs } from './api';

/** A person on the report who can be linked to the victim or offender being edited. */
export interface ReportPersonChoice {
  nameId: string;
  /** The name as the report has it. */
  label: string;
  /** Why they are on the report: their entries ("Victim 1, Witness 2"), or the arrest or citation naming them. */
  detail: string;
}

/**
 * The roles (NameInvolvementRole values, the picklist's defaults) put first for each kind of entry; an agency's own
 * roles follow in the report's order. The order only saves a look down the list: everyone eligible is offered.
 */
const firstRoles = { victim: ['Victim'], offender: ['Suspect', 'Arrestee'] } as const;

const noName = '00000000-0000-0000-0000-000000000000';

/**
 * The report's people who can be linked to the entry being edited, those in the entry's own role first, each person
 * once. `entryId` is the victim or offender being edited (none for a new one): its own link does not leave anyone out,
 * but `linkedNameId`, the person linked in the form now, is not offered again.
 */
export function reportPersonChoices(
  persons: ReportPersons | undefined,
  nibrs: IncidentNibrs,
  kind: 'victim' | 'offender',
  { entryId, linkedNameId }: { entryId: string | undefined; linkedNameId: string | null },
): ReportPersonChoice[] {
  if (!persons) return [];
  const entries = kind === 'victim' ? nibrs.victims : nibrs.offenders;
  const taken = new Set(
    entries.filter((e) => e.id !== entryId).flatMap((e) => (e.details.nameId ? [e.details.nameId] : [])),
  );
  if (linkedNameId) taken.add(linkedNameId);
  const first: readonly string[] = firstRoles[kind];

  const found = new Map<
    string,
    { label: string; details: string[]; pseudonym: boolean; first: boolean; order: number }
  >();
  const offer = (nameId: string, label: string, detail: string, isFirst: boolean, pseudonym = false) => {
    if (taken.has(nameId)) return;
    const seen = found.get(nameId);
    if (seen) {
      seen.details.push(detail);
      seen.first ||= isFirst;
      seen.pseudonym ||= pseudonym;
    } else found.set(nameId, { label, details: [detail], pseudonym, first: isFirst, order: found.size });
  };

  for (const p of persons.people) {
    if (p.nameWithheld || !p.nameId || p.nameId === noName || p.nameRecordDeleted) continue;
    // A person, by the report's copy; an entry with no copy (from before copies were kept) is of no known type.
    if (p.snapshot?.nameType !== 'Person') continue;
    offer(p.nameId, personName(p), roleText(p), first.includes(p.roleValue ?? ''), Boolean(p.pseudonym));
  }
  // The people a linked arrest or citation names were arrested or cited for the incident: offenders, not victims.
  if (kind === 'offender')
    for (const a of persons.arrestees) {
      if (a.nameWithheld || a.nameNotInIndex || a.nameType !== 'Person' || !a.nameId || a.nameId === noName) continue;
      const number = a.recordNum ?? `No. ${a.recordNumber}`;
      const detail = a.recordType === 'Citation' ? `Cited, citation ${number}` : `Arrest ${number}`;
      offer(a.nameId, a.displayName, detail, true, Boolean(a.pseudonym));
    }

  return [...found.entries()]
    .sort(([, a], [, b]) => Number(b.first) - Number(a.first) || a.order - b.order)
    .map(([nameId, p]) => ({
      nameId,
      label: p.label,
      detail: `${p.details.join(', ')}${p.pseudonym ? ', pseudonym on file' : ''}`,
    }));
}
