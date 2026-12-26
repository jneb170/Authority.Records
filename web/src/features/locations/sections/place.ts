// What the place is called and known by: its names (roadmap 1.12, D6: the first is the one shown first, at most ten), its description,
// the one-line full address and the comments. Lengths are CreateLocationCommandValidator's and LocationRules'.
import { z } from 'zod';
import { maxLength, maxLengthShown } from './rules';

const maxNames = 10;
const nameLength = 250;

/** One name a line, blank lines left out. */
export const nameLines = (text: string) =>
  text
    .split(/\r?\n/)
    .map((n) => n.trim())
    .filter(Boolean);

export const placeSection = {
  id: 'place',
  shape: {
    commonPlaceName: maxLength(nameLength),
    otherNames: z
      .string()
      .refine(
        (v) => nameLines(v).length < maxNames,
        `A location has at most ${maxNames} names, the place name included.`,
      )
      .refine(
        (v) => nameLines(v).every((n) => n.length <= nameLength),
        `Each name must be ${nameLength} characters or fewer.`,
      ),
    placeDescription: maxLengthShown(500),
    address: maxLengthShown(500),
    comments: maxLengthShown(500),
  },
  labels: {
    commonPlaceName: 'Place name',
    otherNames: 'Other names',
    placeDescription: 'Description of the place',
    address: 'Full address',
    comments: 'Comments',
  },
  serverFields: {
    commonplacename: 'commonPlaceName',
    placenames: 'commonPlaceName',
    placedescription: 'placeDescription',
    address: 'address',
    comments: 'comments',
  },
} as const;
