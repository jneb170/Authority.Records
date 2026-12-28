// The incident screen's sections for its Sections menu and the command palette (roadmap 1.23 D18). Every one the screen
// can show: those the user's role or the report leaves out are not on the page, so they are not offered, and the page
// decides the order (layout/screenSections.ts).
import type { FormSection } from '../../layout/screenSections';
import { familyViolenceHeadingId } from './familyViolence';
import { choiceFields, timeFields, type IncidentFormValues } from './incidentForm';

export const incidentSections: readonly FormSection<keyof IncidentFormValues>[] = [
  { id: 'incident-review-heading', label: 'Supervisor review' },
  { id: 'incident-reopen-request-heading', label: 'Request to reopen' },
  { id: 'incident-records-check-heading', label: 'Records check' },
  { id: 'sec-numbers', label: 'Report numbers', fields: ['incidentNum', 'cfsNum', 'localNum'] },
  {
    id: 'sec-when',
    label: 'When and where',
    fields: [...timeFields, ...timeFields.map((f) => choiceFields[f]), 'locationId'],
  },
  { id: 'sec-officers', label: 'Officers' },
  { id: 'sec-offenses', label: 'Offenses' },
  { id: 'sec-desc', label: 'Description', fields: ['description'] },
  { id: 'sec-narratives', label: 'Narratives' },
  { id: 'sec-attachments', label: 'Attachments' },
  { id: 'sec-property', label: 'Property' },
  { id: 'sec-digital-evidence', label: 'Digital evidence' },
  { id: 'sec-vehicles', label: 'Vehicles' },
  { id: 'sec-people', label: 'People' },
  { id: familyViolenceHeadingId, label: 'Family violence' },
  { id: 'sec-arrests', label: 'Arrests' },
  { id: 'sec-citations', label: 'Citations' },
  { id: 'sec-nibrs', label: 'NIBRS' },
  { id: 'sec-not-on-report', label: 'Not on this report' },
  { id: 'facts-title', label: 'Record' },
  // In the side column, under the Record card, while the report is read and while it is edited (roadmap 4.13 PR 4).
  { id: 'sec-evidence-holds', label: 'Evidence holds' },
];
