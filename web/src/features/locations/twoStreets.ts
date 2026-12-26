// An intersection typed into one street box ("15th St & K Ave"), as it had to be before locations had kinds (roadmap 1.12, D3): what
// the form offers to make an intersection of. The server's review queue lists such addresses by the same signs (D26).
import { parseStreet, type PicklistValue } from './parseStreet';
import type { LocationFormValues } from './locationForm';

/** The two streets, or null when the text does not read as exactly two. */
export function twoStreets(text: string): [string, string] | null {
  const parts = text.split(/\s*[&/]\s*|\s+(?:and|at)\s+/i).map((p) => p.trim());
  return parts.length === 2 && parts[0] && parts[1] ? [parts[0], parts[1]] : null;
}

/** The form's values for the intersection of the two streets typed in the first box, each split into its directions, name and type. */
export function asIntersection(
  values: LocationFormValues,
  lists: { directions: readonly PicklistValue[]; streetTypes: readonly PicklistValue[] },
): Partial<LocationFormValues> | null {
  const streets = twoStreets(values.streetAddress);
  if (!streets) return null;
  const [first, second] = streets.map((s) => parseStreet(s, lists.directions, lists.streetTypes));
  return {
    kind: 'Intersection',
    streetAddress: first?.streetName ?? streets[0],
    // The boxes beside the one text said something of its beginning and its end.
    preDirectionId: first?.preDirectionId ?? values.preDirectionId,
    streetTypeId: first?.streetTypeId ?? '',
    postDirectionId: first?.postDirectionId ?? '',
    crossStreetName: second?.streetName ?? streets[1],
    crossPreDirectionId: second?.preDirectionId ?? '',
    crossStreetTypeId: second?.streetTypeId ?? values.streetTypeId,
    crossPostDirectionId: second?.postDirectionId ?? values.postDirectionId,
  };
}
