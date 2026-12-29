// The property item's sections for its Sections menu and the command palette (roadmap 1.23 D18, PR 8): every one the page
// can show, each with its fields. The page leaves out what the role or the item does not have, and decides the order.
import type { FormSection } from '../../layout/screenSections';
import type { PropertyFormValues } from './propertyForm';

/** The property page's form, which its first headings are named after. */
export const formId = 'property';

export const propertyScreenSections: readonly FormSection<keyof PropertyFormValues>[] = [
  {
    id: `${formId}-what`,
    label: 'What it is',
    fields: [
      'propertyDescriptionCode',
      'isIdentifiable',
      'articleTypeCode',
      'make',
      'model',
      'color',
      'size',
      'description',
    ],
  },
  { id: `${formId}-numbers`, label: 'Numbers', fields: ['serialNumberState', 'serialNumber', 'ownerAppliedNumber'] },
  {
    id: `${formId}-firearm`,
    label: 'Firearm',
    fields: ['gunTypeCode', 'gunMakeCode', 'caliber', 'barrelLength', 'finish', 'importer'],
  },
  { id: 'property-cross-references', label: 'Cross-references' },
  { id: 'property-reports', label: 'Your agency’s reports' },
  { id: 'property-attachments', label: 'Attachments' },
  { id: 'property-record', label: 'Record' },
];
