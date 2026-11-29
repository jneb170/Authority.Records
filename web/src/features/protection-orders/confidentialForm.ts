// The confidential details' form (D11): each protected person's address, phone, workplace and child care or school,
// and each protected place's description. Typed from the contract; the limits mirror the domain's
// (ProtectionOrder.PhoneMaxLength and the rest, PostalAddressValidator). The save replaces every contact and description
// of the order, so the body names every protected person and place still on it, with what was loaded for those this
// form did not change. The server checks everything again.
import { z } from 'zod';
import type { components } from '../../api/schema.gen';
import type { ProtectionOrder } from './api';
import { Limits } from './orderForm';

type Schemas = components['schemas'];
export type ConfidentialDetails = Schemas['ProtectionOrderConfidentialDetailsDto'];
export type ConfidentialBody = Schemas['ProtectionOrderConfidentialDetailsRequest'];
type PostalAddress = Schemas['PostalAddress'];

// Modules.Records.Domain/Entities/ProtectionOrder.cs.
export const ConfidentialLimits = {
  phone: 30,
  workplaceName: 100,
  childCareOrSchool: 300,
  placeDescription: 300,
} as const;

const text = (max: number, label: string) => z.string().max(max, `${label} can be at most ${max} characters.`);
const state = z
  .string()
  .trim()
  .refine((v) => v === '' || /^[A-Za-z]{2}$/.test(v), 'The state is its two-letter code.');

const address = (label: string) => ({
  street: text(Limits.street, `${label}: the street`),
  city: text(Limits.city, `${label}: the city`),
  state,
  zip: text(Limits.zip, `${label}: the ZIP code`),
  county: text(Limits.county, `${label}: the county`),
  /** Kept as loaded: the form does not edit it, and the save would otherwise clear it. */
  countyCode: z.string(),
});

const contact = z.object({
  partyId: z.string(),
  home: z.object(address('The address')),
  phone: text(ConfidentialLimits.phone, 'The phone'),
  workplaceName: text(ConfidentialLimits.workplaceName, 'The workplace'),
  work: z.object(address("The workplace's address")),
  childCareOrSchool: text(ConfidentialLimits.childCareOrSchool, 'The child care or school'),
});

export const confidentialFormSchema = z.object({
  contacts: z.array(contact),
  places: z.array(
    z.object({
      placeId: z.string(),
      description: text(ConfidentialLimits.placeDescription, "A place's description"),
    }),
  ),
});
export type ConfidentialFormValues = z.input<typeof confidentialFormSchema>;
type AddressValues = ConfidentialFormValues['contacts'][number]['home'];

function addressValues(a: PostalAddress | null | undefined): AddressValues {
  return {
    street: a?.street ?? '',
    city: a?.city ?? '',
    state: a?.state ?? '',
    zip: a?.zip ?? '',
    county: a?.county ?? '',
    countyCode: a?.countyCode ?? '',
  };
}

/** The form as loaded: one row per protected person and per place on the order, in the order's own sequence. */
export function confidentialValues(
  order: ProtectionOrder,
  details: ConfidentialDetails | undefined,
): ConfidentialFormValues {
  return {
    contacts: order.parties
      .filter((p) => p.role === 'Protected')
      .map((p) => {
        const c = details?.contacts.find((x) => x.partyId === p.id);
        return {
          partyId: p.id,
          home: addressValues(c?.address),
          phone: c?.phone ?? '',
          workplaceName: c?.workplaceName ?? '',
          work: addressValues(c?.workplaceAddress),
          childCareOrSchool: c?.childCareOrSchool ?? '',
        };
      }),
    places: order.places.map((p) => ({
      placeId: p.id,
      description: details?.places.find((x) => x.placeId === p.id)?.description ?? '',
    })),
  };
}

const blank = (v: string) => (v.trim() === '' ? null : v.trim());

function toAddress(a: AddressValues): PostalAddress | null {
  if ([a.street, a.city, a.state, a.zip, a.county].every((x) => !x.trim())) return null;
  return {
    street: blank(a.street),
    city: blank(a.city),
    state: blank(a.state)?.toUpperCase() ?? null,
    zip: blank(a.zip),
    county: blank(a.county),
    countyCode: blank(a.countyCode),
  } as PostalAddress;
}

/**
 * The save's body, for the order as it now stands (after a correction saved with it): a person or place the correction
 * removed is left out (the server already removed its details), and one it added has no row yet (its details are added
 * once it has an id, after the save).
 */
export function toConfidentialBody(v: ConfidentialFormValues, order: ProtectionOrder): ConfidentialBody {
  const parties = new Set(order.parties.filter((p) => p.role === 'Protected').map((p) => p.id));
  const places = new Set(order.places.map((p) => p.id));
  return {
    contacts: v.contacts
      .filter((c) => parties.has(c.partyId))
      .map((c) => ({
        partyId: c.partyId,
        address: toAddress(c.home),
        phone: blank(c.phone),
        workplaceName: blank(c.workplaceName),
        workplaceAddress: toAddress(c.work),
        childCareOrSchool: blank(c.childCareOrSchool),
      })),
    places: v.places
      .filter((p) => places.has(p.placeId))
      .map((p) => ({ placeId: p.placeId, description: blank(p.description) })),
  };
}

/** The form's rows that toConfidentialBody sends, in the body's order (the server's indices are the body's). */
export function sentRows(v: ConfidentialFormValues, order: ProtectionOrder) {
  const parties = new Set(order.parties.filter((p) => p.role === 'Protected').map((p) => p.id));
  const places = new Set(order.places.map((p) => p.id));
  return {
    contacts: v.contacts.flatMap((c, i) => (parties.has(c.partyId) ? [i] : [])),
    places: v.places.flatMap((p, i) => (places.has(p.placeId) ? [i] : [])),
  };
}

/** Where a server validation error on the confidential save lands (`Contacts[0].Phone` and the like). */
export function confidentialServerField(name: string): string | undefined {
  const m = /^(Contacts|Places)\[(\d+)\]\.(\w+)(?:\.(\w+))?$/.exec(name);
  if (!m) return undefined;
  const [, list, index, field, sub] = m;
  if (list === 'Places') return field === 'Description' ? `places.${index}.description` : undefined;
  const lower = (s: string) => s.charAt(0).toLowerCase() + s.slice(1);
  if (field === 'Address' && sub) return `contacts.${index}.home.${lower(sub)}`;
  if (field === 'WorkplaceAddress' && sub) return `contacts.${index}.work.${lower(sub)}`;
  if (['Phone', 'WorkplaceName', 'ChildCareOrSchool'].includes(field ?? ''))
    return `contacts.${index}.${lower(field ?? '')}`;
  return undefined;
}
