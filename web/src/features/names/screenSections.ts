// The name profile's sections for its Sections menu and the command palette (roadmap 1.23 D18, PR 8): every one the page
// can show, each with its fields. The page leaves out what the role or the name does not have (an organization has no
// physical description), and decides the order.
import type { FormSection } from '../../layout/screenSections';
import type { NameFormValues } from './nameForm';

export function nameScreenSections(isPerson: boolean): readonly FormSection<keyof NameFormValues>[] {
  return [
    // Other areas' (profileSections.tsx).
    { id: 'name-warrants', label: 'Warrants' },
    { id: 'name-protection-orders', label: 'Protection orders' },
    { id: 'index-field-contacts', label: 'Field contacts' },
    { id: 'name-proposals', label: 'Proposed updates' },
    {
      id: 'name-identity',
      label: isPerson ? 'Identity' : 'Organization',
      fields: [
        'nameType',
        'isUnidentified',
        'lastOrBusinessName',
        'firstName',
        'middleName',
        'suffixId',
        'dateOfBirth',
        'placeOfBirth',
        'deceasedDate',
        'isCitizen',
      ],
    },
    {
      id: 'name-phones',
      label: 'Phone numbers',
      fields: [
        'primaryPhone',
        'primaryPhoneExtension',
        'workPhone',
        'workPhoneExtension',
        'otherPhone',
        'otherPhoneExtension',
      ],
    },
    {
      id: 'name-description',
      label: 'Physical description',
      fields: ['sexId', 'raceId', 'ethnicityId', 'height', 'weightLbs', 'hairColorId', 'eyeColorId', 'skinToneId'],
    },
    {
      id: 'name-identification',
      label: 'Identification',
      fields: [
        'ssn',
        'ssnReplace',
        'ssnProposalId',
        'ssnProposalMasked',
        'fbiNumber',
        'localNumber',
        'fingerprintClassification',
        'driversLicenseNumber',
        'driversLicenseStateId',
      ],
    },
    { id: 'name-mo', label: 'Modus operandi', fields: ['modusOperandi'] },
    { id: 'name-addresses', label: 'Addresses', fields: ['primaryLocationId', 'secondaryLocationId'] },
    { id: 'name-organization', label: 'Type and closed date' },
    { id: 'name-photos', label: 'Photos' },
    { id: 'name-record', label: 'Record' },
    { id: 'name-merge', label: 'Merge' },
    { id: 'name-index-detail', label: 'Name index detail' },
    { id: 'organization-people', label: 'People' },
    { id: 'name-attachments', label: 'Attachments' },
    { id: 'name-merges', label: 'Merge history' },
    { id: 'name-links', label: 'Linked records' },
  ];
}
