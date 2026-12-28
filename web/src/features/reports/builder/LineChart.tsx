// A custom report's line chart over the period (D24: "a line chart (a period), with its table"). The dataviz skill:
// one series per chart, so one hue and no legend, the title naming it; a 2px line from a zero baseline, markers of at
// least 8px, a crosshair and a tooltip on hover or focus, recessive axes, and the table below as the data view. A report
// with a row dimension draws one small chart per row on a shared scale (small multiples), never one hue per row, so
// identity is never carried by colour. The line is SVG drawn in a box of 100 by 100 units, stretched to its width with
// a stroke that does not scale; the markers, labels and tooltip are HTML placed by percentage, so text keeps the text
// tokens and wraps, and each marker is a link to the records its figure counted (D19) where it has any.
// The home page's trend adds one thing: the same figures a period earlier (`earlier`), drawn behind the series as a
// line in the muted ink with no markers, so the two differ by more than colour, each named in a legend and in the tooltip.
import { useState, type ReactNode } from 'react';
import styles from './builder.module.css';

export interface LinePoint {
  key: string;
  label: string;
  value: number | null;
  /** The figure as it reads ("12", "25.0%", "n/a"). */
  text: string;
  /** Renders the marker as a control that lists the records counted (a button with the given class and children). */
  link?: (props: { className: string; children: ReactNode; label: string }) => ReactNode;
}

export interface LineChartProps {
  title: string;
  subtitle?: string;
  points: LinePoint[];
  /** The top of the scale, shared by small multiples; the points' own largest value when left out. */
  max?: number;
  /** A small chart of a set: lower, with its title smaller. */
  small?: boolean;
  /** How the scale's top reads, as the points do ("25.0%" for a rate); a plain number when left out. */
  formatValue?: (value: number) => string;
  /** Names the series in the legend and the tooltip, when `earlier` is drawn beside it ("Last 12 months"). */
  name?: string;
  /** The same figures a period earlier, point for point, drawn behind the series for comparison. */
  earlier?: EarlierSeries;
  /**
   * A chart still being read, holding its place with stand-in points: its caption shows, its plot is laid out unseen, and
   * a screen reader is told nothing of it (the page says it is counting).
   */
  pending?: boolean;
}

export interface EarlierSeries {
  /** Names it in the legend and the tooltip ("The year before"). */
  name: string;
  /** One per point of the series, in its order; null where there is no figure. */
  points: { value: number | null; text: string }[];
}

/**
 * The most points whose markers are controls: past it (a year by day), a tab stop and a touch target per point would
 * crowd the plot, so the markers are only marks and the table below lists each figure's records.
 */
const maxControls = 40;

/** The runs of points a line joins: a figure there is none of (n/a) breaks the line rather than reading as zero. */
function segmentsOf(values: (number | null)[], x: (i: number) => number, y: (v: number) => number): string[] {
  const segments: string[] = [];
  let current: string[] = [];
  values.forEach((v, i) => {
    if (v === null) {
      if (current.length) segments.push(current.join(' '));
      current = [];
    } else current.push(`${x(i)},${y(v)}`);
  });
  if (current.length) segments.push(current.join(' '));
  return segments;
}

export function LineChart(props: LineChartProps) {
  const { title, subtitle, points, max, small, formatValue, name, earlier, pending } = props;
  const [active, setActive] = useState<number | null>(null);
  const before = earlier?.points.slice(0, points.length) ?? [];
  const top = Math.max(max ?? 0, ...points.map((p) => p.value ?? 0), ...before.map((p) => p.value ?? 0));
  const scale = top > 0 ? top : 1;
  const x = (i: number) => (points.length > 1 ? (i / (points.length - 1)) * 100 : 50);
  const y = (v: number) => 100 - (v / scale) * 100;
  const segments = segmentsOf(
    points.map((p) => p.value),
    x,
    y,
  );
  const earlierSegments = segmentsOf(
    before.map((p) => p.value),
    x,
    y,
  );
  const shown = active !== null ? points[active] : undefined;
  const at = active ?? 0;
  const controls = points.length <= maxControls;

  return (
    <figure
      className={[styles.lineChart, small && styles.lineChartSmall, pending && styles.lineChartPending]
        .filter(Boolean)
        .join(' ')}
      aria-hidden={pending}
    >
      <figcaption className={styles.lineCaption}>
        <span className={small ? styles.lineTitleSmall : styles.lineTitle}>{title}</span>
        {subtitle && <span className={styles.lineSubtitle}>{subtitle}</span>}
      </figcaption>
      {earlier && (
        // Two series: each is named beside a sample of its mark, so neither is told by colour alone.
        <ul className={styles.lineLegend}>
          <li>
            <span className={`${styles.lineSample} ${styles.lineSampleSeries}`} aria-hidden="true" />
            {name ?? title}
          </li>
          <li>
            <span className={`${styles.lineSample} ${styles.lineSampleEarlier}`} aria-hidden="true" />
            {earlier.name}
          </li>
        </ul>
      )}
      <div className={styles.linePlotArea}>
        <div className={styles.lineAxis} aria-hidden="true">
          <span>{formatValue ? formatValue(top) : top.toLocaleString()}</span>
          <span>0</span>
        </div>
        <div className={styles.linePlot} onPointerLeave={() => setActive(null)}>
          <svg className={styles.lineSvg} viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
            <line className={styles.lineBaseline} x1="0" y1="100" x2="100" y2="100" />
            {shown && <line className={styles.lineCrosshair} x1={x(at)} y1="0" x2={x(at)} y2="100" />}
            {earlierSegments.map((s) => (
              <polyline key={`earlier ${s}`} className={styles.linePathEarlier} points={s} />
            ))}
            {segments.map((s) => (
              <polyline key={s} className={styles.linePath} points={s} />
            ))}
          </svg>
          <ol className={styles.lineMarkers} aria-hidden={controls ? undefined : true}>
            {points.map((p, i) => {
              if (p.value === null) return null;
              const was = before[i];
              const pointName = `${p.label}: ${p.text}${earlier && was ? `, ${earlier.name.toLowerCase()} ${was.text}` : ''}`;
              const place = { left: `${x(i)}%`, top: `${y(p.value)}%` };
              const events = {
                onPointerEnter: () => setActive(i),
                onFocus: () => setActive(i),
                onBlur: () => setActive(null),
              };
              return (
                // The marker's place is the one computed style (frontend-conventions: no inline style but a computed value).
                <li key={p.key} className={styles.lineMarkerItem} style={place} {...events}>
                  {controls && p.link ? (
                    p.link({
                      className: styles.lineMarker ?? '',
                      label: `${pointName}, list the records counted`,
                      children: <span className={styles.lineDot} />,
                    })
                  ) : (
                    <span className={styles.lineMarker}>
                      <span className={styles.lineDot} />
                      {controls && <span className="sr-only">{pointName}</span>}
                    </span>
                  )}
                </li>
              );
            })}
          </ol>
          {shown && (
            <div
              className={styles.lineTooltip}
              style={{ left: `${x(at)}%`, top: `${y(shown.value ?? 0)}%` }}
              aria-hidden="true"
            >
              <span>{shown.label}</span>
              <strong>{shown.text}</strong>
              {earlier && before[at] && (
                <span>
                  {earlier.name}: {before[at].text}
                </span>
              )}
            </div>
          )}
        </div>
      </div>
      <div className={styles.lineTicks} aria-hidden="true">
        <span>{points[0]?.label}</span>
        {points.length > 1 && <span>{points[points.length - 1]?.label}</span>}
      </div>
    </figure>
  );
}
