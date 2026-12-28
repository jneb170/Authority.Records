// Sections other areas add to the name profile (NameScreen), each given the name's id: the warrants on the person
// (roadmap 1.16, first, D28), the protection orders (roadmap 1.18) and the field contacts (roadmap 1.17). A section shows itself only to a user
// who may read what it shows, and renders nothing otherwise (a record type the user cannot read is not shown at all,
// never as "none"). Each area adds one line here, as it does in router.tsx; the profile renders them in this order,
// above its own cards.
import type { ReactNode } from 'react';
import { FieldContactsOnName } from '../field-contacts/ContactsOnIndex';
import { ProtectionOrdersOnName } from '../protection-orders/ProtectionOrdersOnName';
import { WarrantsOnName } from '../warrants/WarrantsOnName';

/** `merged`: the record was merged away (its records follow the person to `mergedIntoNameId`, the name kept). */
export type NameProfileSection = (props: {
  nameId: string;
  merged?: boolean;
  mergedIntoNameId?: string | null | undefined;
}) => ReactNode;

export const nameProfileSections: NameProfileSection[] = [WarrantsOnName, ProtectionOrdersOnName, FieldContactsOnName];
