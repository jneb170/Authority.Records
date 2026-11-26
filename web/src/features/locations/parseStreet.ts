// A street as one string ("N Oak Ave NW", "East Park Boulevard") split into pre-direction, street name,
// post-direction and street type, each matched to the agency's picklist items. A port of
// Modules.Records.Application/Locations/StreetParser.cs, with its test cases (parseStreet.test.ts), plus the
// long-form directions ("North") that LocationParseHelper.cs also accepted. Used to strip directions and the street
// type from a typed street name before looking for possible matches, and by the map to fill the street fields.

export interface PicklistValue {
  id: string;
  /** The item's code, as the picklist stores it ("N", "Ave"). */
  value: string;
}

export interface ParsedStreet {
  preDirectionId?: string;
  streetName?: string;
  postDirectionId?: string;
  streetTypeId?: string;
}

/** StreetParser.StreetTypeSynonyms: long forms Google writes, to the codes the picklist holds. */
const streetTypeSynonyms: Record<string, string> = {
  street: 'St',
  avenue: 'Ave',
  boulevard: 'Blvd',
  drive: 'Dr',
  court: 'Ct',
  lane: 'Ln',
  place: 'Pl',
  road: 'Rd',
  highway: 'Hwy',
  parkway: 'Pkwy',
  way: 'Way',
  circle: 'Cir',
  trail: 'Trl',
  terrace: 'Ter',
};

/** LocationParseHelper.DirectionAliases. */
const directionSynonyms: Record<string, string> = {
  north: 'N',
  south: 'S',
  east: 'E',
  west: 'W',
  northeast: 'NE',
  northwest: 'NW',
  southeast: 'SE',
  southwest: 'SW',
};

function find(items: readonly PicklistValue[], token: string, synonyms: Record<string, string>) {
  const lower = token.toLowerCase();
  const direct = items.find((i) => i.value.toLowerCase() === lower);
  if (direct) return direct.id;
  const code = synonyms[lower];
  return code ? items.find((i) => i.value.toLowerCase() === code.toLowerCase())?.id : undefined;
}

export function parseStreet(
  route: string | null | undefined,
  directions: readonly PicklistValue[],
  streetTypes: readonly PicklistValue[],
): ParsedStreet {
  const tokens = (route ?? '').trim().split(/\s+/).filter(Boolean);
  if (tokens.length === 0) return {};
  let start = 0;
  let end = tokens.length - 1;
  const result: ParsedStreet = {};

  // 1. Pre-direction: the first token, unless every word after it is a street type ("North Ave" is a street named
  // North, as StreetParser.cs reads it, since it does not know "North" as a direction).
  const isType = (t: string) => find(streetTypes, t, streetTypeSynonyms) !== undefined;
  const pre =
    tokens.length === 1 || tokens.slice(1).some((t) => !isType(t))
      ? find(directions, tokens[start] as string, directionSynonyms)
      : undefined;
  if (pre) {
    result.preDirectionId = pre;
    start++;
  }

  // 2. Post-direction: the last token, before the street type, so "Oak Ave NW" is NW and then Ave. Never the only
  // token left ("N NW" is pre-direction N on a street named NW).
  if (start < end) {
    const post = find(directions, tokens[end] as string, directionSynonyms);
    if (post) {
      result.postDirectionId = post;
      end--;
    }
  }

  // 3. Street type: the last token left.
  if (start <= end) {
    const type = find(streetTypes, tokens[end] as string, streetTypeSynonyms);
    if (type) {
      result.streetTypeId = type;
      end--;
    }
  }

  // 4. What remains is the street name.
  if (start <= end) result.streetName = tokens.slice(start, end + 1).join(' ');
  return result;
}
