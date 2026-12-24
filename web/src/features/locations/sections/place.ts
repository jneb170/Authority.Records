// The place and notes section: common place name, coordinates, the one-line full address and comments.
// Lengths are CreateLocationCommandValidator's. The server refuses new coordinates that are no point but keeps recorded ones it
// cannot read, so the form has no rule of its own (the screen shows a hint when they do not read as latitude and longitude).
import { maxLength, maxLengthShown } from './rules';

export const placeSection = {
  id: 'place',
  title: 'Place and notes',
  shape: {
    commonPlaceName: maxLength(250),
    coordinates: maxLengthShown(100),
    address: maxLengthShown(500),
    comments: maxLengthShown(500),
  },
  labels: {
    commonPlaceName: 'Common place name',
    coordinates: 'GPS coordinates',
    address: 'Full address',
    comments: 'Comments',
  },
  serverFields: {
    commonplacename: 'commonPlaceName',
    coordinates: 'coordinates',
    address: 'address',
    comments: 'comments',
  },
} as const;
