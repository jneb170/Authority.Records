// The activity map with no street map behind it: the records the reader may open, or the hot-spot squares, laid over a
// drawing of the agency's own boundaries (its beats, where it has them). It needs no map key and sends nothing to
// anybody, so it shows at once, where Google's map waits for "Show map". Records near each other on the drawing are one
// mark with their count, as on the street map; a mark of one record carries its type's letter, so a type is never told
// by colour. Choosing a mark hands its records to the page, which lists them with their links. The list under the map
// holds every record and is the way a screen reader reads them.
import { useEffect, useMemo, useRef, useState } from 'react';
import { BoundaryDrawing } from '../geofile/BoundaryDrawing';
import { sheet, type Box, type Project } from '../geofile/drawing';
import type { Area } from '../geofile/api';
import type { AnalyticsMapMarker, HotSpotCell } from './api';
import { bounds } from './cluster';
import { markerTitle, typeLabels, typeLetter, type MappedType } from './mapLabels';
import styles from './analytics.module.css';

export interface BeatMapProps {
  areas: readonly Area[];
  markers: readonly AnalyticsMapMarker[];
  /** "Drawing of 21 records, last 7 days, over 4 patrol beats". */
  label: string;
  /** The records at a mark the user chose: the page lists them with their links. */
  onSelect: (points: AnalyticsMapMarker[]) => void;
  /** The hot-spot layer: when given, these squares are drawn, shaded by their count, in place of the records. */
  heat?: readonly HotSpotCell[] | undefined;
}

/** A mark's room on screen, in CSS pixels: a touch target, so marks never overlap. */
const markPx = 48;
/** The sheet's width assumed before it is measured (and where it cannot be, in a test). */
const assumedWidth = 640;
/** A square narrower than this on screen has no room for its count, which the list beside the map holds. */
const figurePx = 22;

export interface Mark {
  key: string;
  /** Where it goes, in the sheet's units. */
  x: number;
  y: number;
  points: AnalyticsMapMarker[];
}

/**
 * The records as marks: those in the same cell of a grid over the sheet are one mark, at their middle, and two marks
 * that still stand closer than most of a cell (either side of a grid line) are joined, so no mark covers another.
 */
export function marksOf(markers: readonly AnalyticsMapMarker[], project: Project, cell: number): Mark[] {
  const cells = new Map<string, { x: number; y: number; points: AnalyticsMapMarker[] }>();
  for (const m of markers) {
    const [x, y] = project(m.lng, m.lat);
    const key = `${Math.floor(x / cell)}:${Math.floor(y / cell)}`;
    const found = cells.get(key);
    if (found) {
      found.x += x;
      found.y += y;
      found.points.push(m);
    } else cells.set(key, { x, y, points: [m] });
  }
  const marks = [...cells.entries()].map(([key, c]) => ({
    key,
    x: c.x / c.points.length,
    y: c.y / c.points.length,
    points: c.points,
  }));
  const near = cell * 0.7;
  for (let i = 0; i < marks.length; i++) {
    for (let j = i + 1; j < marks.length; j++) {
      const a = marks[i];
      const b = marks[j];
      if (!a || !b || Math.hypot(a.x - b.x, a.y - b.y) >= near) continue;
      const n = a.points.length + b.points.length;
      marks[i] = {
        key: a.key,
        x: (a.x * a.points.length + b.x * b.points.length) / n,
        y: (a.y * a.points.length + b.y * b.points.length) / n,
        points: [...a.points, ...b.points],
      };
      marks.splice(j, 1);
      // The joined mark has moved: look at the others again from the start.
      j = i;
    }
  }
  return marks;
}

/** "12 records: 8 incidents, 3 arrests, 1 citation". */
export function markName(points: readonly AnalyticsMapMarker[]): string {
  const [only] = points;
  if (points.length === 1 && only) return markerTitle(only);
  const parts = (Object.keys(typeLabels) as MappedType[]).flatMap((type) => {
    const n = points.filter((p) => p.recordType === type).length;
    const word = typeLabels[type].toLowerCase();
    return n === 0 ? [] : [`${n.toLocaleString()} ${n === 1 ? word.replace(/s$/, '') : word}`];
  });
  return `${points.length.toLocaleString()} records: ${parts.join(', ')}`;
}

const percent = (value: number, of: number) => `${(100 * value) / of}%`;

export function BeatMap({ areas, markers, label, onSelect, heat }: BeatMapProps) {
  const frame = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(assumedWidth);
  const [chosen, setChosen] = useState<string>();

  // The marks' grid follows the drawing's width on screen, so a mark keeps a thumb's room on a phone.
  useEffect(() => {
    const node = frame.current?.querySelector('svg');
    if (!node || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(([entry]) => {
      const measured = entry?.contentRect.width ?? 0;
      if (measured > 0) setWidth(measured);
    });
    observer.observe(node);
    return () => observer.disconnect();
  }, []);

  // Room for a record placed outside every boundary, or a square beyond them.
  const also = useMemo<Box | undefined>(
    () =>
      heat
        ? bounds(
            heat.flatMap((c) => [
              { lat: c.south, lng: c.west },
              { lat: c.north, lng: c.east },
            ]),
          )
        : bounds(markers),
    [heat, markers],
  );
  const perPx = sheet.width / width;
  const most = Math.max(1, ...(heat ?? []).map((c) => c.count));

  return (
    <div ref={frame} className={styles.beatMap}>
      <BoundaryDrawing
        areas={areas}
        chosen={undefined}
        label={label}
        also={also}
        overlay={(project) =>
          heat
            ? heat.map((c) => {
                const [left, top] = project(c.west, c.north);
                const [right, bottom] = project(c.east, c.south);
                const wide = (right - left) / perPx;
                return (
                  <span
                    key={`${c.south},${c.west}`}
                    className={styles.square}
                    title={`${c.count.toLocaleString()} records`}
                    // The square's place and the depth of its shade are computed (frontend-conventions).
                    style={{
                      left: percent(left, sheet.width),
                      top: percent(top, sheet.height),
                      width: percent(right - left, sheet.width),
                      height: percent(bottom - top, sheet.height),
                    }}
                  >
                    <span className={styles.squareShade} style={{ opacity: 0.2 + 0.6 * (c.count / most) }} />
                    {wide >= figurePx && <span className={styles.squareFigure}>{c.count.toLocaleString()}</span>}
                  </span>
                );
              })
            : marksOf(markers, project, markPx * perPx).map((mark) => {
                const [only] = mark.points;
                const single = mark.points.length === 1 && only ? only : undefined;
                // Named by its records, so the mark stays the one chosen only while it holds the same ones.
                const id = mark.points.map((p) => `${p.recordType}:${p.recordId}`).join('|');
                return (
                  <button
                    key={mark.key}
                    type="button"
                    className={styles.mark}
                    aria-label={markName(mark.points)}
                    aria-pressed={chosen === id}
                    title={markName(mark.points)}
                    style={{ left: percent(mark.x, sheet.width), top: percent(mark.y, sheet.height) }}
                    onClick={() => {
                      setChosen(id);
                      onSelect(mark.points);
                    }}
                  >
                    <span className={single ? styles.markOne : styles.markMany}>
                      {single ? typeLetter(single.recordType) : mark.points.length.toLocaleString()}
                    </span>
                  </button>
                );
              })
        }
      />
      <p className={styles.note}>
        {heat
          ? 'A darker square holds more records; the list below gives each count.'
          : 'A letter is one record (I incident, A arrest, C citation); a number is that many records near each other. Choose a mark to list its records.'}
      </p>
    </div>
  );
}
