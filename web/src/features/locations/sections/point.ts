// The point (roadmap 1.12, D4): two numbers and where they came from. The rules mirror LocationRules.CheckPoint. What a map pick says
// of its point (`pointSource`, `pointQuality`) counts only while the numbers are still the ones it gave (`pointFrom`): numbers typed
// over them were typed.
import { z } from 'zod';

export const pointSection = {
  id: 'point',
  shape: {
    latitude: z.string(),
    longitude: z.string(),
    pointFrom: z.string(),
    pointSource: z.string(),
    pointQuality: z.string(),
    /** "yes" takes away coordinate text that nobody could read as a point. */
    dismissCoordinates: z.string(),
  },
  labels: {
    latitude: 'Latitude',
    longitude: 'Longitude',
    pointFrom: 'Coordinates',
    pointSource: 'Coordinates',
    pointQuality: 'Coordinates',
    dismissCoordinates: 'Recorded coordinate text',
  },
  serverFields: {
    latitude: 'latitude',
    longitude: 'longitude',
    coordinates: 'latitude',
    coordinatesource: 'latitude',
    geocodequality: 'latitude',
    dismissunreadcoordinates: 'dismissCoordinates',
  },
} as const;

export interface Point {
  lat: number;
  lng: number;
}

/** A number typed in decimal degrees, or undefined. Not `Number(text)` alone: that reads "", "0x1F" and "1e2". */
export const degrees = (text: string): number | undefined =>
  /^\s*[+-]?(\d+(\.\d*)?|\.\d+)\s*$/.test(text) ? Number(text) : undefined;

const six = (n: number) => Math.round(n * 1e6) / 1e6;

/** The two numbers as the server keeps them, to six decimals: whether two points are the same is told by this text. */
export const pointText = (p: Point) => `${six(p.lat)},${six(p.lng)}`;

/** The point the two boxes hold, or undefined while they hold none that can be saved. */
export function typedPoint(values: { latitude: string; longitude: string }): Point | undefined {
  const lat = degrees(values.latitude);
  const lng = degrees(values.longitude);
  return lat === undefined || lng === undefined || pointProblems(values).length > 0 ? undefined : { lat, lng };
}

/** What stops the two boxes from being saved, by field: both or neither, in range, and not the 0, 0 of a device with no position. */
export function pointProblems(values: {
  latitude: string;
  longitude: string;
}): { field: 'latitude' | 'longitude'; message: string }[] {
  const [lat, lng] = [degrees(values.latitude), degrees(values.longitude)];
  const blank = { lat: !values.latitude.trim(), lng: !values.longitude.trim() };
  if (blank.lat && blank.lng) return [];
  const problems: { field: 'latitude' | 'longitude'; message: string }[] = [];
  if (blank.lat) problems.push({ field: 'latitude', message: 'Give both the latitude and the longitude, or neither.' });
  else if (lat === undefined)
    problems.push({ field: 'latitude', message: 'Enter decimal degrees, for example 33.0198.' });
  else if (Math.abs(lat) > 90) problems.push({ field: 'latitude', message: 'The latitude must be from -90 to 90.' });
  if (blank.lng)
    problems.push({ field: 'longitude', message: 'Give both the latitude and the longitude, or neither.' });
  else if (lng === undefined)
    problems.push({ field: 'longitude', message: 'Enter decimal degrees, for example -96.6989.' });
  else if (Math.abs(lng) > 180)
    problems.push({ field: 'longitude', message: 'The longitude must be from -180 to 180.' });
  if (problems.length === 0 && lat !== undefined && lng !== undefined && six(lat) === 0 && six(lng) === 0)
    problems.push({
      field: 'latitude',
      message: 'Latitude 0, longitude 0 is what a device gives when it has no position. Give the point, or clear both.',
    });
  return problems;
}

/** South and east: no US state or territory is there, so the pair was probably typed longitude first. Said, never refused. */
export const looksSwapped = (values: { latitude: string; longitude: string }) =>
  (degrees(values.latitude) ?? 0) < 0 && (degrees(values.longitude) ?? 0) > 0;

/**
 * "32.7767, -96.797" pasted as one text, or null when it is not that. "-96,6989" is one number with a comma typed for its decimal point,
 * not two: with no space after the comma, the second number needs a sign, or both a decimal point.
 */
export function pastedPair(text: string | null | undefined): { latitude: string; longitude: string } | null {
  const match = /^\s*([+-]?\d+(?:\.\d*)?)\s*,(\s*)([+-]?\d+(?:\.\d*)?)\s*$/.exec(text ?? '');
  if (!match) return null;
  const [, latitude, space, longitude] = match as unknown as [string, string, string, string];
  const isPair = space !== '' || /^[+-]/.test(longitude) || (latitude.includes('.') && longitude.includes('.'));
  return isPair ? { latitude, longitude } : null;
}

const sources: Record<string, string> = {
  Geocoder: 'From an address search',
  Gps: "From a device's position",
  MapPin: 'Pinned on the map',
  Typed: 'Typed in',
  Unspecified: 'Source not recorded',
  Legacy: 'Recorded before sources were kept',
};
const qualities: Record<string, string> = {
  Rooftop: 'matched to the building',
  Interpolated: 'estimated along the street',
  Center: 'the middle of the street or area',
  Approximate: 'approximate',
};

/** "From an address search, estimated along the street, within 30 meters": how far a reader can trust the point. */
export function sourceText(source: string | null | undefined, quality?: string | null, accuracyMeters?: number | null) {
  const text = [
    source ? sources[source] : undefined,
    quality ? qualities[quality] : undefined,
    accuracyMeters == null ? undefined : `within ${accuracyMeters} meters`,
  ]
    .filter(Boolean)
    .join(', ');
  return text ? text.charAt(0).toUpperCase() + text.slice(1) : '';
}
