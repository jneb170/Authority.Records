// A single-series bar chart for a report (the dataviz skill: one hue, so no legend; thin bars from one baseline with a
// rounded data end; the value at the tip in the text colour; the table beside it is the data view). It is drawn in
// HTML, so every label wraps on phone width and keeps the text tokens; a bar's length is the one computed style. A bar
// whose figure the drill-down can list is a link to it, the whole row its target.
import type { ReactNode } from 'react';
import styles from './reports.module.css';

export interface BarItem {
  key: string;
  label: string;
  value: number | null;
  /** The figure as it reads ("12", "25.0%", "n/a"). */
  text: string;
  /** A few quiet words under the label that the figure needs beside it ("7 last year", "2 of 5 cleared"). */
  note?: string;
  /** Renders the bar's row as a link to its drill-down (a router Link with the given class and children). */
  link?: (props: { className: string; children: ReactNode }) => ReactNode;
}

export interface BarChartProps {
  /** Names the chart: what is measured, by what ("Offenses by FBI category"). */
  title: string;
  /** Under the title: the period, and that the table below holds the figures. */
  subtitle?: string;
  items: BarItem[];
  /** The top of the scale where it is not the longest bar's own: 100 for shares, so half the track reads as half. */
  max?: number;
  /**
   * A chart still being read, holding its place with stand-in rows: its caption shows, its bars are laid out unseen, and
   * a screen reader is told nothing of it (the page says it is counting).
   */
  pending?: boolean;
}

export function BarChart({ title, subtitle, items, max: top, pending }: BarChartProps) {
  const max = Math.max(top ?? 0, ...items.map((i) => i.value ?? 0));
  return (
    <figure className={pending ? `${styles.chart} ${styles.chartPending}` : styles.chart} aria-hidden={pending}>
      <figcaption className={styles.chartCaption}>
        <span className={styles.chartTitle}>{title}</span>
        {subtitle && <span className={styles.chartSubtitle}>{subtitle}</span>}
      </figcaption>
      <ul className={styles.bars}>
        {items.map((item) => {
          const share = max > 0 && item.value ? (item.value / max) * 100 : 0;
          const body = (
            <>
              <span className={styles.barLabel}>
                {item.label}
                {item.note && <span className={styles.barNote}> {item.note}</span>}
              </span>
              {/* A space between label and figure in the link's name; a grid lays no box for it. */}{' '}
              <span className={styles.barTrack}>
                {/* The bar's length is the one computed value (frontend-conventions: no inline style but a computed value). */}
                <span className={styles.barSpace}>
                  {share > 0 && <span className={styles.bar} style={{ width: `${share}%` }} />}
                  <span className={styles.barValue}>{item.text}</span>
                </span>
              </span>
            </>
          );
          return (
            <li key={item.key} className={styles.barItem}>
              {item.link ? (
                item.link({
                  className: styles.barRow ?? '',
                  children: (
                    <>
                      {body}
                      <span className="sr-only">, list the records counted</span>
                    </>
                  ),
                })
              ) : (
                <span className={styles.barRow}>{body}</span>
              )}
            </li>
          );
        })}
      </ul>
    </figure>
  );
}
