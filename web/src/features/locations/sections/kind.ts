// What a location is (roadmap 1.12, D1), chosen first: the form then shows only what that kind has. The codes and labels are
// LocationKinds'; what each kind needs and refuses is LocationRules.Check's, which decides.
import { z } from 'zod';

export const locationKinds = [
  { id: 'Address', label: 'Street address' },
  { id: 'Intersection', label: 'Intersection' },
  { id: 'NamedPlace', label: 'Named place' },
  { id: 'DescribedPlace', label: 'Described place' },
  { id: 'CoordinatesOnly', label: 'Coordinates only' },
] as const;

export type LocationKind = (typeof locationKinds)[number]['id'];

const kindIds = locationKinds.map((k) => k.id) as [LocationKind, ...LocationKind[]];

/** A kind as stored, or a street address where the read does not say (every location was one before 1.12). */
export const locationKind = (value: string | null | undefined): LocationKind =>
  kindIds.find((k) => k === value) ?? 'Address';

export const kindLabel = (kind: string | null | undefined) =>
  locationKinds.find((k) => k.id === locationKind(kind))?.label ?? '';

/** What the kind is for, from the (i) beside it. */
export const kindHelp =
  'Intersection: two streets, no number. Named place: a park, school or business known by name. Described place: a spot ' +
  'in words, such as "behind the grain elevator". Coordinates only: a point on the map.';

export const kindSection = {
  id: 'kind',
  shape: { kind: z.enum(kindIds) },
  labels: { kind: 'Kind of location' },
  serverFields: { kind: 'kind' },
} as const;
