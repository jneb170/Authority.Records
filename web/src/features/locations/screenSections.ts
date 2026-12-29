// The location page's sections for its Sections menu and the command palette (roadmap 1.23 D18, PR 8), and the parts of its
// form they are read from. Every one the page can show, each with its fields: the page leaves out what the role or the
// place does not have, and decides the order.
import type { FormSection } from '../../layout/screenSections';
import { locationLabels, type LocationField } from './locationForm';
import type { LocationKind } from './sections/kind';
import { pointSection } from './sections/point';

/** The location page's form, which its first headings are named after. */
export const formId = 'location';

/** The optional parts of the form and their fields: folded away while every one is blank. */
export const parts = [
  { key: 'point', headingId: 'sec-point', first: 'latitude', fields: ['latitude', 'longitude'] },
  {
    key: 'about',
    headingId: 'sec-about',
    first: 'commonPlaceName',
    fields: ['commonPlaceName', 'otherNames', 'placeDescription', 'premiseTypeCode', 'floors', 'address', 'comments'],
  },
] as const satisfies readonly { key: string; headingId: string; first: LocationField; fields: LocationField[] }[];
export type PartKey = (typeof parts)[number]['key'];

/** The fields that say what a place of this kind is, shown first and not again among the optional ones. */
export const leadFields: Record<LocationKind, readonly LocationField[]> = {
  Address: [],
  Intersection: [],
  NamedPlace: ['commonPlaceName'],
  DescribedPlace: ['placeDescription'],
  CoordinatesOnly: ['latitude', 'longitude'],
};

/** What an optional part of the form holds for a place of this kind: not what is shown first (`leadFields`). */
const ownFields = (kind: LocationKind, fields: readonly LocationField[]) =>
  leadFields[kind].some((f) => f === 'latitude' && fields.includes(f))
    ? [] // The point as a whole: where it came from goes with its two numbers.
    : fields.filter((f) => !leadFields[kind].includes(f));

/** The sections of a location of this kind: what it is found by is in "Where it is", the rest in its own part. */
export function locationScreenSections(kind: LocationKind): readonly FormSection<LocationField>[] {
  const point = ownFields(kind, Object.keys(pointSection.labels) as LocationField[]);
  const about = ownFields(kind, parts[1].fields);
  const where = (Object.keys(locationLabels) as LocationField[]).filter(
    (f) => !point.includes(f) && !about.includes(f),
  );
  return [
    { id: 'location-hazard-notes', label: 'Hazard notes' },
    { id: `${formId}-sec-where`, label: 'Where it is', fields: where },
    { id: `${formId}-sec-map`, label: 'Map' },
    { id: 'sec-point', label: 'Coordinates', fields: point },
    { id: 'sec-about', label: 'About the place', fields: about },
    { id: 'facts-title', label: 'Record' },
    { id: 'location-attachments', label: 'Attachments' },
    { id: 'index-field-contacts', label: 'Field contacts' },
    { id: 'organizations-here', label: 'Organizations here' },
  ];
}
