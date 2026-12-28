// The organization types (roadmap 1.13, D2): fixed codes with fixed labels, read from the server
// (GET /names/organization-types), never a list of the screen's own, so a label cannot drift from the server's.
import { useQuery } from '@tanstack/react-query';
import { organizationTypesQuery, type OrganizationType } from '../api';

export interface OrganizationTypes {
  types: OrganizationType[];
  /** The label of a stored code (any letter case, as the server matches it), or the code itself until the list loads. */
  labelOf: (code: string | null | undefined) => string | undefined;
  /** Why the list could not be read, if it could not. */
  error: unknown;
}

export function useOrganizationTypes(): OrganizationTypes {
  const { data, error } = useQuery(organizationTypesQuery);
  const types = data ?? [];
  return {
    types,
    labelOf: (code) => labelOfType(types, code),
    error,
  };
}

export function labelOfType(types: OrganizationType[], code: string | null | undefined): string | undefined {
  if (!code) return undefined;
  return types.find((t) => t.code.toLowerCase() === code.toLowerCase())?.label ?? code;
}

/**
 * D3: no gang type, no membership. Said beside every place an organization's type is chosen, so nobody records a
 * criminal street gang as an "other" organization.
 */
export const organizationTypeHelp =
  'What kind of organization this is. A criminal street gang is not recorded here: gang intelligence has rules of its own, and this index holds no members.';
