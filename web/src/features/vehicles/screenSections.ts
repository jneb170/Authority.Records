// The vehicle page's sections for its Sections menu and the command palette (roadmap 1.23 D18, PR 8): every one it can
// show, each with its fields. The page leaves out what the role or the vehicle does not have, and decides the order.
import type { FormSection } from '../../layout/screenSections';
import type { VehicleFormValues } from './vehicleForm';

/** The vehicle page's form, which its first headings are named after. */
export const formId = 'vehicle';

export const vehicleScreenSections: readonly FormSection<keyof VehicleFormValues>[] = [
  {
    id: `${formId}-identity`,
    label: 'Identification',
    fields: ['vinState', 'vin', 'vinOverrideReason', 'ownerAppliedNumber'],
  },
  {
    id: `${formId}-description`,
    label: 'Description',
    fields: [
      'modelYear',
      'makeCode',
      'model',
      'modelCode',
      'styleCode',
      'vehicleTypeCode',
      'primaryColorCode',
      'secondaryColorCode',
      'features',
    ],
  },
  { id: 'vehicle-plates', label: 'Plates' },
  { id: 'vehicle-people', label: 'Owners and people' },
  { id: 'vehicle-status', label: 'Status' },
  { id: 'vehicle-cross-references', label: 'Cross-references' },
  { id: 'vehicle-reports', label: 'Your agency’s reports' },
  { id: 'index-field-contacts', label: 'Field contacts' },
  { id: 'vehicle-attachments', label: 'Attachments' },
  { id: 'vehicle-record', label: 'Record' },
];
