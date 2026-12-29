// The Sections menus of the name, location, property and vehicle pages (roadmap 1.23 D18, PR 8) against the screens'
// source: a section whose id is wrong is left out of the menu without a word, and a field in no section is an error the
// menu does not count. The incident's own: incidents/incidentSections.test.ts.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { FormSection } from '../layout/screenSections';
import { locationLabels } from './locations/locationForm';
import { formId as locationForm, leadFields, locationScreenSections } from './locations/screenSections';
import type { LocationKind } from './locations/sections/kind';
import { nameFormLabels } from './names/nameForm';
import { nameScreenSections } from './names/screenSections';
import { propertyLabels } from './property/propertyForm';
import { formId as propertyForm, propertyScreenSections } from './property/screenSections';
import { formId as vehicleForm, vehicleScreenSections } from './vehicles/screenSections';
import { vehicleLabels } from './vehicles/vehicleForm';

/**
 * The ids of the headings a page renders that can take the focus: an h2 with `tabIndex={-1}`, or a name's `Card` or its
 * photos, which draw their h2 with the id they are given. An id written with the form's name, or held in a constant
 * first, is read as what it comes to.
 */
function headingsOf(formId: string, files: string[]) {
  return files.flatMap((file) => {
    let text = readFileSync(resolve(import.meta.dirname, file), 'utf8')
      .replaceAll(/\$\{(props\.)?formId\}/g, formId)
      .replaceAll(/\{`([^`$]*)`\}/g, '"$1"');
    for (const [, name, value] of [...text.matchAll(/const (titleId|headingId) = ['`]([^'`$]+)['`]/g)])
      text = text.replaceAll(`id={${name}}`, `id="${value}"`);
    return [
      ...(text.match(/<h2\b[^>]*>/g) ?? []).filter((tag) => tag.includes('tabIndex={-1}')),
      ...(text.match(/<(Card|RecordPhotos)\b[^>]*/g) ?? []),
    ].flatMap((tag) => /\b(?:id|headingId)="([^"]+)"/.exec(tag)?.[1] ?? []);
  });
}

const fieldContacts = 'field-contacts/ContactsOnIndex.tsx';
const headings = {
  vehicle: headingsOf(vehicleForm, [
    'vehicles/VehicleScreen.tsx',
    'vehicles/VehicleSections.tsx',
    'vehicles/VehicleFields.tsx',
    fieldContacts,
  ]),
  property: headingsOf(propertyForm, ['property/PropertyScreen.tsx', 'property/PropertyFields.tsx']),
  location: headingsOf(locationForm, [
    'locations/LocationScreen.tsx',
    'locations/LocationFields.tsx',
    'locations/HazardNotes.tsx',
    'locations/OrganizationsHere.tsx',
    'locations/map/LocationMap.tsx',
    fieldContacts,
  ]),
  name: headingsOf('', [
    'names/NameScreen.tsx',
    'names/nameCards.tsx',
    'names/profile/NameIndexDetail.tsx',
    'names/proposals/ProposedUpdates.tsx',
    'names/organizations/OrganizationPanel.tsx',
    'names/organizations/OrganizationPeople.tsx',
    'names/merges/NameMergeHistory.tsx',
    'names/merges/NameLinks.tsx',
    'warrants/WarrantsOnName.tsx',
    'protection-orders/ProtectionOrdersOnName.tsx',
    fieldContacts,
  ]),
};

const pages: [keyof typeof headings, readonly FormSection<string>[]][] = [
  ['vehicle', vehicleScreenSections],
  ['property', propertyScreenSections],
  ['location', locationScreenSections('Address')],
  ['name', nameScreenSections(true)],
];

it.each(pages.flatMap(([page, sections]) => sections.map((s) => [page, s.label, s.id] as const)))(
  'the %s page: %s is its heading %s',
  (page, _, id) => {
    expect(headings[page]).toContain(id);
  },
);

/** The form's fields that are asked for only while the record is made: its page shows none of them. */
const onlyWhenNew: string[] = [
  // The first plate; later ones are recorded on the vehicle's page.
  'plateNumber',
  'plateStateCode',
  'plateStateUnknown',
  'plateExpiryYear',
  'plateNonExpiring',
  'plateTypeCode',
  // An organization's type and premises have a form of their own on its page, and a person's identifiers a section.
  'organizationType',
  'premisesLocationId',
  'identifiers',
];

it.each([
  ['the vehicle', vehicleScreenSections, vehicleLabels],
  ['the property item', propertyScreenSections, propertyLabels],
  ['a person', nameScreenSections(true), nameFormLabels],
  ...(Object.keys(leadFields) as LocationKind[]).map(
    (kind) => [`a location: ${kind}`, locationScreenSections(kind), locationLabels] as const,
  ),
] as [string, readonly FormSection<string>[], Record<string, string>][])(
  'holds every field of the form in one section: %s',
  (_, sections, labels) => {
    const fields = sections.flatMap((s) => s.fields ?? []);
    expect([...fields].sort()).toEqual(
      Object.keys(labels)
        .filter((f) => !onlyWhenNew.includes(f))
        .sort(),
    );
  },
);
