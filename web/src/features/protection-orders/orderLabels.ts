// The error summary's link text for each field of the order form (ErrorSummary, components/form.tsx).
import type { FieldPath } from 'react-hook-form';
import type { OrderFormValues } from './orderForm';

export const orderLabels: Partial<Record<FieldPath<OrderFormValues>, string>> = {
  typeId: 'Type',
  issuingCourtName: 'Issuing court',
  issuingCourtOri: 'Court ORI',
  issuingState: 'Issuing state',
  judgeName: 'Judge or magistrate',
  courtCaseNumber: 'Court case #',
  issuedOn: 'Issued',
  effectiveOn: 'In effect from',
  receivedOn: 'Received',
  receivedFrom: 'Received from',
  bradyIndicator: 'Firearms prohibition (Brady)',
  restrainedStreet: "Restrained person's street",
  restrainedCity: "Restrained person's city",
  restrainedState: "Restrained person's state",
  restrainedZip: "Restrained person's ZIP",
  restrainedCounty: "Restrained person's county",
  otherTerms: 'Other terms',
  restrained: 'Restrained person',
  protectedParties: 'Protected persons',
  conditions: 'Conditions',
  places: 'Protected places',
  expiryKind: 'How the order states its end',
  expiresOn: 'Expires on',
  expiresAtTime: 'Expiry time',
};
