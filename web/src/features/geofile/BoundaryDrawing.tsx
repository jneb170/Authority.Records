// A version's boundaries as a drawing, with no street map and no call to anybody: what an officer looks for (which beat is beside mine) and what an
// administrator checks before a draft is put in force, beside the boundaries it changes. The list beside it holds every area, and is the
// way a screen reader reads them.
// The analytics page draws on the same sheet (its own map, with no key): a figure written in each area under its code, with the area shaded by
// it, and marks of its own laid over the boundaries. The page writes every figure beside the drawing
// too, so the shade is never the only way to read one.
import { useMemo, type ReactNode } from 'react';
import type { Area } from './api';
import { boxOf, labelPoint, pathOf, projection, sheet, type Box, type Project } from './drawing';
import styles from './geofile.module.css';

/** What is written in an area under its code, and how dark the area is drawn for it. */
export interface AreaFigure {
  /** The figure as it reads ("12"). */
  text: string;
  /** Its size against the largest figure drawn, from 0 to 1. */
  share: number;
}

/** The lightest and the darkest an area's shade goes: its lines and its code stay readable over both. */
const shadeFrom = 0.1;
const shadeTo = 0.75;

/** With more areas than this, a code is written on the one chosen only: they would cover each other. */
export const mostLabels = 60;

/** With more areas than this, only the codes are written, not each area's figure under it: the two take twice the room. */
export const mostFigures = 24;

/** The sheet of a drawing whose boundaries are still being read, empty, at the size the drawing will take. */
export function DrawingPlace() {
  return (
    <figure className={styles.drawing} aria-hidden="true">
      <div className={styles.sheet} />
    </figure>
  );
}

export function BoundaryDrawing({
  areas,
  before,
  chosen,
  label,
  figures,
  also,
  overlay,
}: {
  areas: readonly Area[];
  /** The boundaries in force, drawn as broken lines over a draft. */
  before?: readonly Area[] | undefined;
  /** The code of the area chosen in the list. */
  chosen: string | undefined;
  /** "Drawing of 4 areas". */
  label: string;
  /** A figure for an area, by its code: written under the code, the area shaded by its share. None for an area whose count is not known. */
  figures?: ReadonlyMap<string, AreaFigure> | undefined;
  /** Room on the sheet for what lies outside every area (a record placed beyond the boundaries). */
  also?: Box | undefined;
  /** Marks laid over the boundaries, placed with the sheet's own projection. */
  overlay?: ((project: Project) => ReactNode) | undefined;
}) {
  const drawn = useMemo(() => {
    const box = boxOf([...[...areas, ...(before ?? [])].map((a) => a.box), also]);
    if (!box) return undefined;
    const project = projection(box);
    const shapes = areas.flatMap((area) => {
      const path = pathOf(area, project);
      const point = labelPoint(area);
      if (!path || !point) return [];
      const [x, y] = project(point.lng, point.lat);
      return [{ area, path, left: `${(100 * x) / sheet.width}%`, top: `${(100 * y) / sheet.height}%` }];
    });
    return { shapes, project, before: (before ?? []).map((a) => pathOf(a, project)).join('') };
  }, [areas, before, also]);
  if (!drawn) return null;
  const labelled =
    drawn.shapes.length <= mostLabels ? drawn.shapes : drawn.shapes.filter((s) => s.area.code === chosen);
  const writesFigures = figures !== undefined && drawn.shapes.length <= mostFigures;
  // The one chosen last, so that its line is over its neighbors'.
  const inOrder = [...drawn.shapes].sort((a, b) => Number(a.area.code === chosen) - Number(b.area.code === chosen));
  return (
    <figure className={styles.drawing}>
      <div className={styles.sheet}>
        <svg viewBox={`0 0 ${sheet.width} ${sheet.height}`} role="img" aria-label={label}>
          {inOrder.map(({ area, path }) => {
            const figure = figures?.get(area.code);
            const named = area.name === area.code ? area.code : `${area.code} ${area.name}`;
            return (
              <g key={area.code}>
                <path d={path} fillRule="evenodd" className={area.code === chosen ? styles.areaChosen : styles.area}>
                  <title>{figure ? `${named}: ${figure.text}` : named}</title>
                </path>
                {figure && figure.share > 0 && (
                  // The shade's depth is the one computed value (frontend-conventions: no inline style but a computed value).
                  <path
                    d={path}
                    fillRule="evenodd"
                    className={styles.areaShade}
                    style={{ fillOpacity: shadeFrom + (shadeTo - shadeFrom) * Math.min(figure.share, 1) }}
                  />
                )}
              </g>
            );
          })}
          {drawn.before && <path d={drawn.before} className={styles.before} />}
        </svg>
        {labelled.map(({ area, left, top }) => (
          <span
            key={area.code}
            aria-hidden="true"
            className={area.code === chosen ? `${styles.code} ${styles.codeChosen}` : styles.code}
            style={{ left, top }}
          >
            {area.code}
            {writesFigures && figures.get(area.code) && (
              <span className={styles.codeFigure}>{figures.get(area.code)?.text}</span>
            )}
          </span>
        ))}
        {overlay?.(drawn.project)}
      </div>
      {drawn.before && <figcaption>Broken lines: the boundaries in force today.</figcaption>}
    </figure>
  );
}
