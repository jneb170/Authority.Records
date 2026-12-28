// The activity map with no street map behind it: the records the reader may open, or the hot-spot squares, laid over a
// drawing of the agency's own boundaries (its beats, where it has them). It needs no map key and sends nothing to
// anybody: what shows where the agency has no map key, or the reader closed the street map. Records near each other on the drawing are one
// mark with their count, as on the street map; a mark of one record carries its type's letter, so a type is never told
// by colour. Choosing a mark hands its records to the page, which lists them with their links. The list under the map
// holds every record and is the way a screen reader reads them.
import { useEffect, useMemo, useRef, useState } from 'react';
import { BoundaryDrawing } from '../geofile/BoundaryDrawing';
import { boxOf, sheet, type Box, type Project } from '../geofile/drawing';
import type { Area } from '../geofile/api';
import type { AnalyticsMapMarker, HotSpotCell } from './api';
import { bounds } from './cluster';
import { cellKey, squareName } from './hotSpots';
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
  /** The square whose records the page lists. */
  chosenCell?: HotSpotCell | undefined;
  onSelectCell?: (cell: HotSpotCell) => void;
}

/** A mark's room on screen, in CSS pixels: a touch target (3rem at its largest), so marks never overlap. */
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
 * The records as marks: those in the same cell of a grid over the sheet are one mark, at their middle, and any two
 * whose squares of a cell still meet (either side of a grid line) are joined, until no mark covers another.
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
  for (let i = 0; i < marks.length; i++) {
    for (let j = i + 1; j < marks.length; j++) {
      const a = marks[i];
      const b = marks[j];
      if (!a || !b || Math.max(Math.abs(a.x - b.x), Math.abs(a.y - b.y)) >= cell) continue;
      const n = a.points.length + b.points.length;
      marks[i] = {
        key: a.key,
        x: (a.x * a.points.length + b.x * b.points.length) / n,
        y: (a.y * a.points.length + b.y * b.points.length) / n,
        points: [...a.points, ...b.points],
      };
      marks.splice(j, 1);
      // The joined mark has moved, perhaps onto one already passed: look at them all again.
      i = -1;
      break;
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

/**
 * How far past the boundaries the sheet reaches for a record outside them, as a share of their own size on each side. A
 * record farther off (an arrest in another county) would shrink every beat to a dot: it is counted under the drawing.
 */
const beyond = 0.5;

/** The boundaries' box with the room round it in which a record is still drawn. */
function drawnBox(areas: readonly Area[]): Box | undefined {
  const box = boxOf(areas.map((a) => a.box));
  if (!box) return undefined;
  const [high, wide] = [(box.north - box.south) * beyond, (box.east - box.west) * beyond];
  return { south: box.south - high, north: box.north + high, west: box.west - wide, east: box.east + wide };
}

const holds = (box: Box | undefined, lat: number, lng: number) =>
  !box || (lat >= box.south && lat <= box.north && lng >= box.west && lng <= box.east);

/** "2 records lie too far from the boundaries to draw; the list below has them." */
function farOffText(n: number, squares: boolean) {
  const what = squares ? 'square' : 'record';
  return n === 1
    ? `1 ${what} lies too far from the boundaries to draw; the list below has it.`
    : `${n.toLocaleString()} ${what}s lie too far from the boundaries to draw; the list below has them.`;
}

const percent = (value: number, of: number) => `${(100 * value) / of}%`;

export function BeatMap({ areas, markers, label, onSelect, heat, chosenCell, onSelectCell }: BeatMapProps) {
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

  // What the sheet reaches: the rest is counted under the drawing, and is in the list with everything else.
  const room = useMemo(() => drawnBox(areas), [areas]);
  const near = useMemo(() => markers.filter((m) => holds(room, m.lat, m.lng)), [markers, room]);
  const nearHeat = useMemo(
    () => heat?.filter((c) => holds(room, (c.south + c.north) / 2, (c.west + c.east) / 2)),
    [heat, room],
  );
  const farOff = heat ? heat.length - (nearHeat?.length ?? 0) : markers.length - near.length;
  // Room for a record placed outside every boundary, or a square beyond them.
  const also = useMemo<Box | undefined>(
    () =>
      nearHeat
        ? bounds(
            nearHeat.flatMap((c) => [
              { lat: c.south, lng: c.west },
              { lat: c.north, lng: c.east },
            ]),
          )
        : bounds(near),
    [nearHeat, near],
  );
  const perPx = sheet.width / width;
  const most = Math.max(1, ...(nearHeat ?? []).map((c) => c.count));

  return (
    <div ref={frame} className={styles.beatMap}>
      <BoundaryDrawing
        areas={areas}
        chosen={undefined}
        label={farOff > 0 ? `${label}, ${farOff.toLocaleString()} of them too far away to draw` : label}
        also={also}
        overlay={(project) =>
          nearHeat
            ? nearHeat.map((c) => {
                const [left, top] = project(c.west, c.north);
                const [right, bottom] = project(c.east, c.south);
                const wide = (right - left) / perPx;
                return (
                  <button
                    key={cellKey(c)}
                    type="button"
                    className={styles.square}
                    aria-label={squareName(c)}
                    aria-pressed={chosenCell !== undefined && cellKey(chosenCell) === cellKey(c)}
                    title={squareName(c)}
                    onClick={() => onSelectCell?.(c)}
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
                  </button>
                );
              })
            : marksOf(near, project, markPx * perPx).map((mark) => {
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
      {!heat && (
        <p className={styles.note}>
          A letter is one record (I incident, A arrest, C citation); a number is that many records near each other.
          Choose a mark to list its records.
        </p>
      )}
      {farOff > 0 && <p className={styles.note}>{farOffText(farOff, heat !== undefined)}</p>}
    </div>
  );
}
