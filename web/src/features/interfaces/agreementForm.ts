// The agreement a connection to another party's system runs under (D3): the form's values, what it checks itself (dates
// that are dates, in order; the ORI's shape), and the request. The server holds the rules (RecordInterfaceAgreementValidator,
// InterfaceConnection.Checked); a part left out is recorded as missing, never refused, unless the connection is on.
import { z } from 'zod';
import { isCalendarDate } from '../admin/dates';
import type { Agreement, AgreementRequest, DestinationKind } from './api';

/** InterfaceConnection.OtherPartyMaxLength and ConfirmedByMaxLength. */
export const textMaxLength = 200;

const date = z.string().refine((v) => !v || isCalendarDate(v), 'Enter a date.');

export const agreementSchema = z
  .object({
    otherParty: z.string().trim().max(textMaxLength, `At most ${textMaxLength} characters.`),
    otherPartyOri: z
      .string()
      .trim()
      .refine((v) => !v || /^[A-Z0-9]{9}$/i.test(v), 'An ORI is nine letters and digits.'),
    destinationKind: z.string(),
    kindConfirmedBy: z.string().trim().max(textMaxLength, `At most ${textMaxLength} characters.`),
    signedOn: date,
    reviewDue: date,
    vendorCloud: z.boolean(),
    securityAddendumSigned: z.boolean(),
    noOtherUseOfData: z.boolean(),
  })
  .superRefine((v, ctx) => {
    if (v.signedOn && v.reviewDue && v.reviewDue <= v.signedOn)
      ctx.addIssue({ code: 'custom', path: ['reviewDue'], message: 'The next review comes after the date signed.' });
  });

export type AgreementValues = z.infer<typeof agreementSchema>;

export const agreementLabels: Record<keyof AgreementValues, string> = {
  otherParty: 'Other party',
  otherPartyOri: 'Other party’s ORI',
  destinationKind: 'What the other party is in law',
  kindConfirmedBy: 'Who confirmed that',
  signedOn: 'Date signed',
  reviewDue: 'Next review',
  vendorCloud: 'The other system is a vendor’s hosted service',
  securityAddendumSigned: 'The vendor signed the CJIS Security Addendum',
  noOtherUseOfData: 'The vendor makes no other use of the data',
};

export const agreementValues = (a: Agreement): AgreementValues => ({
  otherParty: a.otherParty ?? '',
  otherPartyOri: a.otherPartyOri ?? '',
  destinationKind: a.destinationKind,
  kindConfirmedBy: a.kindConfirmedBy ?? '',
  signedOn: a.signedOn ?? '',
  reviewDue: a.reviewDue ?? '',
  vendorCloud: a.vendorCloud,
  securityAddendumSigned: a.securityAddendumSigned,
  noOtherUseOfData: a.noOtherUseOfData,
});

export const agreementRequest = (v: AgreementValues, expectedVersion: number): AgreementRequest => ({
  otherParty: v.otherParty || null,
  otherPartyOri: v.otherPartyOri || null,
  destinationKind: v.destinationKind as DestinationKind,
  kindConfirmedBy: v.kindConfirmedBy || null,
  signedOn: v.signedOn || null,
  reviewDue: v.reviewDue || null,
  vendorCloud: v.vendorCloud,
  // The two promises are a vendor's: what was ticked before the first box was cleared is hidden, and not sent.
  securityAddendumSigned: v.vendorCloud && v.securityAddendumSigned,
  noOtherUseOfData: v.vendorCloud && v.noOtherUseOfData,
  expectedVersion,
});

/** Whether anything of an agreement has been recorded. */
export const hasAgreement = (a: Agreement) =>
  Boolean(
    a.otherParty ||
    a.otherPartyOri ||
    a.signedOn ||
    a.reviewDue ||
    a.kindConfirmedBy ||
    a.vendorCloud ||
    a.destinationKind !== 'Unspecified',
  );
