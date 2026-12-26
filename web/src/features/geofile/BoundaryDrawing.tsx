// A version's boundaries as a drawing, with no street map and no call to anybody: what an officer looks for (which beat is beside mine) and what an
// administrator checks before a draft is put in force, beside the boundaries it changes. The list beside it holds every area, and is the
// way a screen reader reads them.
import { useMemo } from 'react';
import type { Area } from './api';
import { boxOf, labelPoint, pathOf, projection, sheet } from './drawing';
import styles from './geofile.module.css';

/** With more areas than this, a code is written on the one chosen only: they would cover each other. */
export const mostLabels = 60;

export function BoundaryDrawing({
  areas,
  before,
  chosen,
  label,
}: {
  areas: readonly Area[];
  /** The boundaries in force, drawn as broken lines over a draft. */
  before?: readonly Area[] | undefined;
  /** The code of the area chosen in the list. */
  chosen: string | undefined;
  /** "Drawing of 4 areas". */
  label: string;
}) {
  const drawn = useMemo(() => {
    const box = boxOf([...areas, ...(before ?? [])].map((a) => a.box));
    if (!box) return undefined;
    const project = projection(box);
    const shapes = areas.flatMap((area) => {
      const path = pathOf(area, project);
      const point = labelPoint(area);
      if (!path || !point) return [];
      const [x, y] = project(point.lng, point.lat);
      return [{ area, path, left: `${(100 * x) / sheet.width}%`, top: `${(100 * y) / sheet.height}%` }];
    });
    return { shapes, before: (before ?? []).map((a) => pathOf(a, project)).join('') };
  }, [areas, before]);
  if (!drawn) return null;
  const labelled =
    drawn.shapes.length <= mostLabels ? drawn.shapes : drawn.shapes.filter((s) => s.area.code === chosen);
  // The one chosen last, so that its line is over its neighbors'.
  const inOrder = [...drawn.shapes].sort((a, b) => Number(a.area.code === chosen) - Number(b.area.code === chosen));
  return (
    <figure className={styles.drawing}>
      <div className={styles.sheet}>
        <svg viewBox={`0 0 ${sheet.width} ${sheet.height}`} role="img" aria-label={label}>
          {inOrder.map(({ area, path }) => (
            <path
              key={area.code}
              d={path}
              fillRule="evenodd"
              className={area.code === chosen ? styles.areaChosen : styles.area}
            >
              <title>{area.name === area.code ? area.code : `${area.code} ${area.name}`}</title>
            </path>
          ))}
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
          </span>
        ))}
      </div>
      {drawn.before && <figcaption>Broken lines: the boundaries in force today.</figcaption>}
    </figure>
  );
}
