// The entry and correction form of a protection order: its values, the rules that need no server (each names what it
// mirrors), and the request bodies, typed from the contract so a renamed field breaks the type check. The server is
// the authority: ProtectionOrderDetailsValidator and the domain refuse what this lets through, and their 400 lands on
// the fields (serverField). Nothing confidential is in this form: the protected people's contact details and the
// places' descriptions are saved apart, by those who may (D11).
import { z } from 'zod';
import type { components } from '../../api/schema.gen';
import type { ProtectionOrder } from './api';

type Schemas = components['schemas'];
export type CreateOrderBody = Schemas['CreateProtectionOrderCommand'];
export type OrderDetails = Schemas['ProtectionOrderDetails'];

// Column widths and limits (Modules.Records.Domain/Entities/ProtectionOrder.cs, ProtectionOrderValues.cs).
export const Limits = {
  courtName: 100,
  courtOri: 9,
  judgeName: 100,
  courtCaseNumber: 50,
  otherTerms: 2000,
  nameAsOnOrder: 150,
  conditionDetails: 500,
  maxProtected: 10,
  maxConditions: 40,
  maxPlaces: 20,
  maxDistance: 99_999,
  street: 100,
  city: 50,
  zip: 10,
  county: 50,
} as const;

const isoDate = /^\d{4}-\d{2}-\d{2}$/;
const optionalText = (max: number, label: string) => z.string().max(max, `${label} can be at most ${max} characters.`);

const party = z.object({
  partyId: z.string().nullable(),
  nameId: z.string(),
  /** What the picker showed for the name; never sent. */
  nameLabel: z.string(),
  nameAsOnOrder: optionalText(Limits.nameAsOnOrder, 'The name as on the order'),
  relationshipId: z.string(),
  courtExcludedDetails: z.boolean(),
  applicantAddressProtected: z.boolean(),
  pseudonymOnFile: z.boolean(),
  addressConfidentialityParticipant: z.boolean(),
});
export type PartyValues = z.infer<typeof party>;

export const orderFormSchema = z
  .object({
    // ProtectionOrderDetailsValidator: "Choose the order's type." and "The issuing court is required."
    typeId: z.string().min(1, "Choose the order's type."),
    issuingCourtName: z
      .string()
      .trim()
      .min(1, 'The issuing court is required.')
      .max(Limits.courtName, `The issuing court can be at most ${Limits.courtName} characters.`),
    issuingCourtOri: z
      .string()
      .trim()
      .refine((v) => v === '' || v.length === Limits.courtOri, `A court ORI is ${Limits.courtOri} characters.`),
    issuingState: z
      .string()
      .trim()
      .refine((v) => v === '' || /^[A-Za-z]{2}$/.test(v), 'The issuing state is its two-letter code.'),
    judgeName: optionalText(Limits.judgeName, 'The judge or magistrate'),
    courtCaseNumber: optionalText(Limits.courtCaseNumber, 'The court case number'),
    issuedOn: z.string().regex(isoDate, 'The issue date is required.'),
    effectiveOn: z.string().refine((v) => v === '' || isoDate.test(v), 'Enter a date.'),
    receivedOn: z.string().regex(isoDate, 'The date received is required.'),
    receivedFrom: z.enum(['CourtOrClerk', 'Magistrate', 'ProtectedPerson', 'OtherAgency', 'State', 'Other']),
    bradyIndicator: z.enum(['NotDetermined', 'Yes', 'No', 'Unknown']),
    restrainedStreet: optionalText(Limits.street, 'The street'),
    restrainedCity: optionalText(Limits.city, 'The city'),
    restrainedState: z
      .string()
      .trim()
      .refine((v) => v === '' || /^[A-Za-z]{2}$/.test(v), 'The state is its two-letter code.'),
    restrainedZip: optionalText(Limits.zip, 'The ZIP code'),
    restrainedCounty: optionalText(Limits.county, 'The county'),
    otherTerms: optionalText(Limits.otherTerms, 'Other terms'),
    // "An order restrains exactly one person." The picker fills it; a party is a name in the index.
    restrained: party.nullable().refine((p) => p !== null, 'Choose the restrained person from the name index.'),
    // "An order protects one to ten people."
    protectedParties: z
      .array(party)
      .min(1, 'Add the protected person from the name index.')
      .max(Limits.maxProtected, `An order protects at most ${Limits.maxProtected} people.`),
    conditions: z
      .array(
        z.object({
          conditionId: z.string().min(1, 'Choose the condition.'),
          appliesTo: z.enum(['RestrainedPerson', 'AllParties', 'ProtectedPerson']),
          details: optionalText(Limits.conditionDetails, 'The details'),
        }),
      )
      .max(Limits.maxConditions, `An order holds at most ${Limits.maxConditions} conditions.`),
    places: z
      .array(
        z.object({
          placeId: z.string().nullable(),
          kind: z.enum(['Residence', 'WorkplaceOrBusiness', 'ChildCareFacility', 'School', 'Other']),
          minimumDistance: z
            .string()
            .refine(
              (v) => v === '' || (/^\d+(\.\d+)?$/.test(v) && Number(v) > 0 && Number(v) <= Limits.maxDistance),
              `A distance is a number above 0, at most ${Limits.maxDistance}.`,
            ),
          distanceUnit: z.string(),
          descriptionOmittedByCourt: z.boolean(),
        }),
      )
      .max(Limits.maxPlaces, `An order holds at most ${Limits.maxPlaces} protected places.`),
    // The expiry, on entry only: afterwards it changes through an expiry change entry (D6).
    expiryKind: z.enum(['Date', 'NonExpiring', 'NotStated']),
    expiresOn: z.string(),
    expiresAtTime: z.string(),
  })
  .superRefine((v, ctx) => {
    // "The effective date cannot be before the issue date."
    if (v.effectiveOn && v.issuedOn && v.effectiveOn < v.issuedOn)
      ctx.addIssue({ code: 'custom', path: ['effectiveOn'], message: 'It cannot take effect before it was issued.' });
    // "A person may be named on an order only once."
    const ids = [v.restrained?.nameId, ...v.protectedParties.map((p) => p.nameId)].filter(Boolean);
    if (new Set(ids).size !== ids.length)
      ctx.addIssue({
        code: 'custom',
        path: ['protectedParties'],
        message: 'A person may be named on an order only once.',
      });
    // "A condition may be listed once."
    const conditionIds = v.conditions.map((c) => c.conditionId).filter(Boolean);
    if (new Set(conditionIds).size !== conditionIds.length)
      ctx.addIssue({ code: 'custom', path: ['conditions'], message: 'A condition may be listed once.' });
    // A distance needs its unit (the validator's DistanceUnit rule).
    v.places.forEach((p, i) => {
      if (p.minimumDistance && !p.distanceUnit)
        ctx.addIssue({
          code: 'custom',
          path: ['places', i, 'distanceUnit'],
          message: 'Choose the unit of the distance.',
        });
    });
    // CreateProtectionOrderCommandValidator: a date when the order states one, after the issue date.
    if (v.expiryKind === 'Date') {
      if (!isoDate.test(v.expiresOn))
        ctx.addIssue({
          code: 'custom',
          path: ['expiresOn'],
          message: 'An expiry date is required when the order states one.',
        });
      else if (v.issuedOn && v.expiresOn <= v.issuedOn)
        ctx.addIssue({ code: 'custom', path: ['expiresOn'], message: 'The expiry date must be after the issue date.' });
    }
  });

// The form holds the input: the restrained person is null until chosen (the schema refuses that on submit).
export type OrderFormValues = z.input<typeof orderFormSchema>;

/** A new order's form: received today from a court or clerk, the expiry a date to enter. */
export function emptyOrder(today: string): OrderFormValues {
  return {
    typeId: '',
    issuingCourtName: '',
    issuingCourtOri: '',
    issuingState: '',
    judgeName: '',
    courtCaseNumber: '',
    issuedOn: '',
    effectiveOn: '',
    receivedOn: today,
    receivedFrom: 'CourtOrClerk',
    bradyIndicator: 'NotDetermined',
    restrainedStreet: '',
    restrainedCity: '',
    restrainedState: '',
    restrainedZip: '',
    restrainedCounty: '',
    otherTerms: '',
    restrained: null,
    protectedParties: [],
    conditions: [],
    places: [],
    expiryKind: 'Date',
    expiresOn: '',
    expiresAtTime: '',
  };
}

export const emptyParty = (nameId: string, nameLabel: string, partyId: string | null = null): PartyValues => ({
  partyId,
  nameId,
  nameLabel,
  nameAsOnOrder: '',
  relationshipId: '',
  courtExcludedDetails: false,
  applicantAddressProtected: false,
  pseudonymOnFile: false,
  addressConfidentialityParticipant: false,
});

function partyValues(p: Schemas['ProtectionOrderPartyDto']): PartyValues {
  return {
    partyId: p.id,
    nameId: p.nameId,
    nameLabel: p.displayName ?? (p.nameRecordNumber ? `Name #${p.nameRecordNumber}` : 'Name withheld'),
    nameAsOnOrder: p.nameAsOnOrder ?? '',
    relationshipId: p.relationshipId ?? '',
    courtExcludedDetails: p.courtExcludedDetails,
    applicantAddressProtected: p.applicantAddressProtected,
    pseudonymOnFile: p.pseudonymOnFile,
    addressConfidentialityParticipant: p.addressConfidentialityParticipant,
  };
}

/** The form as the order stands, for a correction. The expiry is shown, not edited (D6). */
export function orderValues(order: ProtectionOrder): OrderFormValues {
  const restrained = order.parties.find((p) => p.role === 'Restrained');
  const address = order.restrainedAddress;
  return {
    typeId: order.typeId,
    issuingCourtName: order.issuingCourtName,
    issuingCourtOri: order.issuingCourtOri ?? '',
    issuingState: order.issuingState ?? '',
    judgeName: order.judgeName ?? '',
    courtCaseNumber: order.courtCaseNumber ?? '',
    issuedOn: order.issuedOn,
    effectiveOn: order.effectiveOn === order.issuedOn ? '' : order.effectiveOn,
    receivedOn: order.receivedOn,
    receivedFrom: order.receivedFrom,
    bradyIndicator: order.bradyIndicator,
    restrainedStreet: address?.street ?? '',
    restrainedCity: address?.city ?? '',
    restrainedState: address?.state ?? '',
    restrainedZip: address?.zip ?? '',
    restrainedCounty: address?.county ?? '',
    otherTerms: order.otherTerms ?? '',
    restrained: restrained ? partyValues(restrained) : null,
    protectedParties: order.parties.filter((p) => p.role === 'Protected').map(partyValues),
    conditions: order.conditions.map((c) => ({
      conditionId: c.conditionId,
      appliesTo: c.appliesTo,
      details: c.details ?? '',
    })),
    places: order.places.map((p) => ({
      placeId: p.id,
      kind: p.kind,
      minimumDistance: p.minimumDistance === null ? '' : String(p.minimumDistance),
      distanceUnit: p.distanceUnit ?? '',
      descriptionOmittedByCourt: p.descriptionOmittedByCourt,
    })),
    expiryKind: order.expiryKind,
    expiresOn: order.expiresOn ?? '',
    expiresAtTime: order.expiresAtTime?.slice(0, 5) ?? '',
  };
}

const blank = (v: string) => (v.trim() === '' ? null : v.trim());

function partyInput(p: PartyValues, role: Schemas['ProtectionOrderPartyRole']): Schemas['ProtectionOrderPartyInput'] {
  return {
    partyId: p.partyId,
    role,
    nameId: p.nameId,
    nameAsOnOrder: blank(p.nameAsOnOrder),
    relationshipId: blank(p.relationshipId),
    courtExcludedDetails: p.courtExcludedDetails,
    applicantAddressProtected: p.applicantAddressProtected,
    pseudonymOnFile: p.pseudonymOnFile,
    addressConfidentialityParticipant: p.addressConfidentialityParticipant,
  };
}

/**
 * The order's details as the API takes them. Every field is sent (a save replaces every field). The restrained
 * person's address: the order's view withholds it when it is a protected person's (`withheld`); sent as null then, the
 * server keeps the stored one (UpdateProtectionOrderHandler), so a correction from this form never clears it. Its county
 * code (`stored`), which the form does not show, goes back as stored while the county is unchanged.
 */
export function toDetails(
  v: OrderFormValues,
  withheld = false,
  stored: Schemas['PostalAddress'] | null | undefined = undefined,
): OrderDetails {
  const sameCounty = (stored?.county ?? '').trim().toLowerCase() === v.restrainedCounty.trim().toLowerCase();
  const address =
    withheld ||
    [v.restrainedStreet, v.restrainedCity, v.restrainedState, v.restrainedZip, v.restrainedCounty].every(
      (x) => !x.trim(),
    )
      ? null
      : {
          street: blank(v.restrainedStreet),
          city: blank(v.restrainedCity),
          state: blank(v.restrainedState)?.toUpperCase() ?? null,
          zip: blank(v.restrainedZip),
          county: blank(v.restrainedCounty),
          countyCode: sameCounty ? (stored?.countyCode ?? null) : null,
        };
  return {
    typeId: v.typeId,
    issuingCourtName: v.issuingCourtName.trim(),
    issuingCourtOri: blank(v.issuingCourtOri)?.toUpperCase() ?? null,
    issuingState: blank(v.issuingState)?.toUpperCase() ?? null,
    judgeName: blank(v.judgeName),
    courtCaseNumber: blank(v.courtCaseNumber),
    issuedOn: v.issuedOn,
    effectiveOn: blank(v.effectiveOn),
    receivedOn: v.receivedOn,
    receivedFrom: v.receivedFrom,
    bradyIndicator: v.bradyIndicator,
    restrainedAddress: address,
    otherTerms: blank(v.otherTerms),
    parties: [
      ...(v.restrained ? [partyInput(v.restrained, 'Restrained')] : []),
      ...v.protectedParties.map((p) => partyInput(p, 'Protected')),
    ],
    conditions: v.conditions.map((c) => ({
      conditionId: c.conditionId,
      appliesTo: c.appliesTo,
      details: blank(c.details),
    })),
    places: v.places.map((p) => ({
      placeId: p.placeId,
      kind: p.kind,
      minimumDistance: p.minimumDistance === '' ? null : Number(p.minimumDistance),
      distanceUnit: p.distanceUnit === '' ? null : (p.distanceUnit as NonNullable<Schemas['DistanceUnit']>),
      descriptionOmittedByCourt: p.descriptionOmittedByCourt,
    })),
  } satisfies OrderDetails;
}

export function toCreateBody(v: OrderFormValues): CreateOrderBody {
  return {
    details: toDetails(v),
    expiry: {
      kind: v.expiryKind,
      expiresOn: v.expiryKind === 'Date' ? v.expiresOn : null,
      expiresAtTime: v.expiryKind === 'Date' && v.expiresAtTime ? `${v.expiresAtTime}:00` : null,
    },
  } satisfies CreateOrderBody;
}

/**
 * Where a server validation error lands: the validator's property names (`Details.IssuingCourtName`,
 * `Details.Parties[1].NameAsOnOrder`, `Expiry.ExpiresOn`) mapped to form fields; anything else goes to the summary.
 */
export function serverField(serverName: string): string | undefined {
  const name = serverName.replace(/^Details\./, '').replace(/^Expiry\./, 'Expiry');
  const direct: Record<string, string> = {
    TypeId: 'typeId',
    IssuingCourtName: 'issuingCourtName',
    IssuingCourtOri: 'issuingCourtOri',
    IssuingState: 'issuingState',
    JudgeName: 'judgeName',
    CourtCaseNumber: 'courtCaseNumber',
    IssuedOn: 'issuedOn',
    EffectiveOn: 'effectiveOn',
    ReceivedOn: 'receivedOn',
    ReceivedFrom: 'receivedFrom',
    BradyIndicator: 'bradyIndicator',
    OtherTerms: 'otherTerms',
    Parties: 'protectedParties',
    Conditions: 'conditions',
    Places: 'places',
    'RestrainedAddress.Street': 'restrainedStreet',
    'RestrainedAddress.City': 'restrainedCity',
    'RestrainedAddress.State': 'restrainedState',
    'RestrainedAddress.Zip': 'restrainedZip',
    'RestrainedAddress.County': 'restrainedCounty',
    ExpiryExpiresOn: 'expiresOn',
    ExpiryKind: 'expiryKind',
  };
  if (direct[name]) return direct[name];
  const condition = /^Conditions\[(\d+)\]\.(\w+)$/.exec(name);
  if (condition) {
    const field = { ConditionId: 'conditionId', AppliesTo: 'appliesTo', Details: 'details' }[condition[2] ?? ''];
    return field ? `conditions.${condition[1]}.${field}` : 'conditions';
  }
  const place = /^Places\[(\d+)\]\.(\w+)$/.exec(name);
  if (place) {
    const field = { MinimumDistance: 'minimumDistance', DistanceUnit: 'distanceUnit', Kind: 'kind' }[place[2] ?? ''];
    return field ? `places.${place[1]}.${field}` : 'places';
  }
  return undefined;
}
