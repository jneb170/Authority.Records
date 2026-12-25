// Who a filing can be against, on the filing form, and how the case's screens name them. A victim who has a pseudonym and
// was arrested too (roadmap 1.27) comes from the server by the pseudonym and with no name id, for a user who may not see
// their name: the form still starts, edits and refiles a filing against them, sending no id, and the server takes them from
// the draft, the returned filing or their arrest (CaseFilingSupport.ResolveDetailsAsync).
import type { CaseFiling, CaseFilings } from './api';

type FilingArrest = NonNullable<CaseFilings['arrests']>[number];

/** The form's value for the filing's own defendant, whom the user may not see by name. */
export const ownDefendant = 'withheld';
/** The form's value for an arrest's subject whom the user may not see by name. */
const ofArrest = 'withheld:';

/** The name to show, with the pseudonym beside it for a user who sees both. */
export function shownName(
  name: string,
  pseudonym: string | null | undefined,
  withheld: boolean | null | undefined,
): string {
  return pseudonym && !withheld ? `${name} (pseudonym on file: use ${pseudonym} on anything that leaves)` : name;
}

export const arrestLabel = (a: FilingArrest) => a.arrestNum || `#${a.recordNumber}`;

/** The form's value for the person an arrest is of; undefined for an arrest that names no one. */
export function arrested(a: FilingArrest): string | undefined {
  return a.nameWithheld ? `${ofArrest}${a.arrestId}` : (a.nameId ?? undefined);
}

/** The arrest a chosen defendant is known only by, which therefore has to be sent with them. */
export function onlyKnownBy(defendant: string): string | undefined {
  return defendant.startsWith(ofArrest) ? defendant.slice(ofArrest.length) : undefined;
}

/** What is sent for the chosen defendant: the name record, or null for one the user may not see by name. */
export function defendantSent(defendant: string): string | null {
  return defendant === ownDefendant || onlyKnownBy(defendant) !== undefined ? null : defendant;
}

/** The form's value for the defendant a filing already names. */
export const defendantOf = (filing: CaseFiling): string =>
  filing.nameWithheld ? ownDefendant : filing.defendantNameId;

/**
 * The arrest can go with the chosen defendant: theirs, or of no one named. An arrest of someone the user may not see by name is
 * known by the pseudonym alone. On a draft that is enough: the server refuses one of somebody else with the same pseudonym. A
 * refiling goes against whoever is arrested, so there only the arrest the returned filing has fits its defendant, and any other
 * is chosen as its own person.
 */
export function canGoWith(a: FilingArrest, defendant: string, filing?: CaseFiling, isEdit = false): boolean {
  if (onlyKnownBy(defendant) !== undefined) return a.arrestId === onlyKnownBy(defendant);
  if (defendant === ownDefendant)
    return a.nameWithheld
      ? a.arrestId === filing?.arrestId || (isEdit && a.pseudonym === filing?.pseudonym)
      : !a.nameId;
  return a.nameWithheld ? !defendant : !a.nameId || !defendant || a.nameId === defendant;
}

/** The people the form offers as the defendant. A draft against someone the user may not see by name keeps them. */
export function defendantOptions(
  data: CaseFilings,
  filing: CaseFiling | undefined,
  isEdit: boolean,
): { id: string; label: string }[] {
  const own = filing?.nameWithheld
    ? [{ id: ownDefendant, label: `${filing.defendantName ?? 'Name withheld'} – named on filing ${filing.number}` }]
    : [];
  if (own.length > 0 && isEdit) return own;
  return [
    ...own,
    ...(data.defendants ?? []).map((d) => ({
      id: d.nameId,
      label: `${shownName(d.name, d.pseudonym, false)}${d.dateOfBirth ? ` (${d.dateOfBirth})` : ''} – ${d.roles}`,
    })),
    ...(data.arrests ?? [])
      .filter((a) => a.nameWithheld && !(own.length > 0 && a.arrestId === filing?.arrestId))
      .map((a) => ({
        id: `${ofArrest}${a.arrestId}`,
        label: `${a.name ?? 'Name withheld'} – Arrest ${arrestLabel(a)}`,
      })),
  ];
}
