// The prior-name prompt's rule (roadmap 1.13 PR 5b, D6): which save renames an organization, and the answer given.
import type { Name } from '../api';
import type { NameFormValues } from '../nameForm';

/** The answer to "Keep the old name as a prior name?" for one new name: the last day it was used, or null (not kept). */
export interface PriorNameAnswer {
  newName: string;
  until: string | null;
}

/**
 * The new name when the save renames an organization that stays one (its name changed in this edit), else undefined. A
 * person, or a name becoming an organization or a person in the same save, is not asked: the server keeps a prior name
 * only for an organization whose name changes.
 */
export function renamesOrganization(
  stored: Pick<Name, 'nameType' | 'lastOrBusinessName'>,
  values: Pick<NameFormValues, 'nameType' | 'lastOrBusinessName'>,
  nameChanged: boolean,
): string | undefined {
  if (stored.nameType !== 'Business' || values.nameType !== 'Business' || !nameChanged) return undefined;
  const next = values.lastOrBusinessName.trim();
  if (!next || next.toLowerCase() === stored.lastOrBusinessName.trim().toLowerCase()) return undefined;
  return next;
}
