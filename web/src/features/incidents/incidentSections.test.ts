// The incident's list for the Sections menu (roadmap 1.23 D18) against the source of the screen: a section whose id is
// wrong is left out of the menu without a word, and a field in no section is an error the menu does not count.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { familyViolenceHeadingId } from './familyViolence';
import { incidentFormSchema } from './incidentForm';
import { incidentSections } from './incidentSections';

// The files that render the report's headings: a section in a file of its own is added here.
const sources = [
  'IncidentScreen.tsx',
  'IncidentSideColumn.tsx',
  'OfficersSection.tsx',
  'FamilyViolenceSection.tsx',
  'review/ReviewSlot.tsx',
  'review/ReopenRequestSlot.tsx',
  'review/RecordsCheck.tsx',
  '../evidence/DigitalEvidenceCard.tsx',
  '../evidence/HoldsPanel.tsx',
].map((f) => readFileSync(resolve(import.meta.dirname, f), 'utf8'));

// An h2 that takes the focus, or a component given the id for the h2 it renders. Other components take a headingId too,
// but only to name themselves by a heading the screen renders, so theirs prove nothing.
const headings = sources
  .flatMap((s) => [
    ...(s.match(/<h2\b[^>]*>/g) ?? []).filter((tag) => tag.includes('tabIndex={-1}')),
    ...(s.match(/<(IncidentArrestsSection|IncidentCitationsSection)\b[^>]*>/g) ?? []),
    ...(s.match(/<EmptyParts\b[^>]*>/g) ?? []),
    // A part of the report's form draws its own heading, h2 or h3 (components/FormPart.tsx, FormPart.test.tsx).
    ...(s.match(/<FormPart\s+headingId="[^"]+"/g) ?? []),
    // The state report's line draws its own h2 with the id it is given (nibrs/NibrsPart.tsx, NibrsSection.test.tsx).
    ...(s.match(/<NibrsSection\b[\s\S]*?\/>/g) ?? []),
    ...(s.match(/<HoldsCard\b[^>]*>/g) ?? []).filter((tag) => tag.includes('headingLevel="section"')),
  ])
  .flatMap((tag) => {
    // The family violence section's h2 takes the constant the list imports, under this name.
    if (tag.includes(' id={headingId}')) return [familyViolenceHeadingId];
    return /\b(?:id|headingId)="([^"]+)"/.exec(tag)?.[1] ?? [];
  });

it.each(incidentSections.map((s) => [s.label, s.id]))('%s is the heading %s of the report', (_, id) => {
  expect(headings).toContain(id);
});

it('holds every field of the form in one section', () => {
  const fields = incidentSections.flatMap((s) => s.fields ?? []);
  const { shape } = incidentFormSchema('America/Chicago', {} as Parameters<typeof incidentFormSchema>[1]);
  expect([...fields].sort()).toEqual(Object.keys(shape).sort());
});
