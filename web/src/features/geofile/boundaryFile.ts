// What a boundary file seems to hold, read in the browser before it is sent, so that the person picks the property that holds the beat's code
// from the file's own instead of typing its name. A help only: the server reads the file itself and decides (GeoJsonAreaReader.cs).
import { formatSize } from '../../components/attachmentForm';
import type { BoundaryUpload } from './api';

/** AreaFileLimits.MaxMegabytes. */
const maxMegabytes = 20;
/** Area.CodeMaxLength. */
const codeMaxLength = 20;

export const boundaryFileTypes = ['.geojson', '.json', '.csv'] as const;

export const formatOf = (file: File): BoundaryUpload['format'] | undefined =>
  /\.csv$/i.test(file.name) ? 'AddressRanges' : /\.(geo)?json$/i.test(file.name) ? 'GeoJson' : undefined;

/** Why the file is not worth sending; undefined when it is. */
export function fileProblem(file: File): string | undefined {
  if (!formatOf(file))
    return 'Choose a .geojson, .json or .csv file. A shapefile is saved as GeoJSON in your mapping software first.';
  if (file.size === 0) return 'The file is empty.';
  if (file.size > maxMegabytes * 1024 * 1024)
    return `This file is ${formatSize(file.size)}. A boundary file is at most ${maxMegabytes} MB.`;
  return undefined;
}

export interface FileProperty {
  name: string;
  /** Up to three values, for the choice's words. */
  samples: string[];
  /** Every feature has it, each another value short enough for a code. */
  isCode: boolean;
  /** Fewer values than features: what several areas share, as the beats of a district do. */
  isShared: boolean;
}

/** The properties the features of a GeoJSON file have; undefined when it is no such file, which the server then says. */
export async function readProperties(file: File): Promise<FileProperty[] | undefined> {
  let features: unknown;
  try {
    features = (JSON.parse(await file.text()) as { features?: unknown } | null)?.features;
  } catch {
    return undefined;
  }
  if (!Array.isArray(features) || features.length === 0) return undefined;
  const values = new Map<string, string[]>();
  for (const feature of features as ({ properties?: unknown } | null)[]) {
    const properties = feature?.properties;
    if (typeof properties !== 'object' || properties === null) continue;
    for (const [name, value] of Object.entries(properties)) {
      const text = typeof value === 'string' || typeof value === 'number' ? String(value).trim() : '';
      const found = values.get(name) ?? [];
      if (text) found.push(text);
      values.set(name, found);
    }
  }
  return [...values]
    .filter(([, found]) => found.length > 0)
    .map(([name, found]) => {
      const distinct = new Set(found.map((v) => v.toUpperCase())).size;
      return {
        name,
        samples: [...new Set(found)].slice(0, 3),
        isCode:
          found.length === features.length &&
          distinct === found.length &&
          found.every((v) => v.length <= codeMaxLength),
        isShared: distinct < found.length,
      };
    });
}

// The row numbers that mapping software adds by itself: a code for no beat.
const rowNumber = /^(objectid|fid|gid|ogc_fid|shape.*|globalid)(_?\d+)?$/i;
const codeName = /code|beat|dist|sector|zone|tract|area|num|_no$|^no$|id$/i;
const nameName = /name|desc|label|title/i;
const parentName = /dist|sector|zone|division|precinct|parent|region/i;

export interface PropertyChoice {
  code: string | undefined;
  name: string | undefined;
  parent: string | undefined;
}

/** The properties that most likely hold the code, the name and the parent's code; undefined where nothing speaks for one. */
export function likelyProperties(properties: readonly FileProperty[], hasParent: boolean): PropertyChoice {
  const codes = properties.filter((p) => p.isCode && !rowNumber.test(p.name));
  const code =
    codes.find((p) => codeName.test(p.name) && !nameName.test(p.name)) ?? codes.find((p) => !nameName.test(p.name));
  const rest = properties.filter((p) => p !== code);
  const parent = hasParent
    ? rest.find((p) => p.isShared && parentName.test(p.name) && !nameName.test(p.name))
    : undefined;
  return { code: code?.name, name: rest.find((p) => nameName.test(p.name))?.name, parent: parent?.name };
}

/** "BEAT_NO (11, 12, 21)": the property with what it holds. */
export const propertyLabel = (p: FileProperty) => {
  const shown = p.samples.map((s) => (s.length > 24 ? `${s.slice(0, 23)}…` : s)).join(', ');
  return `${p.name} (${shown})`;
};
