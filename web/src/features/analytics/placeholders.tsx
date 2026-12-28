// What holds a figure's or a chart's place on the analytics page while it is read, so that nothing below it, the activity
// map above all, moves as the answers come in. Each is the real tile or chart with stand-in figures that are never seen,
// so it takes its room by the same styles at every width; how many rows a chart is given is what the reports usually
// answer. What answers with nothing to show gives its place up.
import { BarChart, type BarItem } from '../reports/BarChart';
import { LineChart } from '../reports/builder/LineChart';
import styles from './analytics.module.css';

const counting = 'Counting…';

/** Rows of a bar chart as long as the real ones' usual labels, so that they wrap alike on a phone. */
const standInRows = (count: number, note?: string): BarItem[] =>
  Array.from({ length: count }, (_, i) => ({
    key: String(i),
    label: 'All other offenses (12)',
    value: 1,
    text: '1',
    ...(note ? { note } : {}),
  }));

const months = Array.from({ length: 12 }, (_, i) => ({ key: String(i), label: 'Jan 2026', value: 1, text: '1' }));

export function BarPlace({
  title,
  subtitle,
  rows,
  note,
}: {
  title: string;
  subtitle: string;
  rows: number;
  note?: string;
}) {
  return <BarChart pending title={title} subtitle={subtitle} items={standInRows(rows, note)} />;
}

export function LinePlace({ title }: { title: string }) {
  return <LineChart pending title={title} subtitle={counting} name="Last 12 months" points={months} />;
}

interface StandInTile {
  title: string;
  /** Has the prior period and last year under its figure; a count of what is open now has a line saying so. */
  compared: boolean;
  report: boolean;
}

const tile = (title: string, compared: boolean, report: boolean): StandInTile => ({ title, compared, report });

/** The summary's tiles as the server gives them to a reader of each record type (GetAnalyticsSummaryQuery), in order. */
export function standInTiles(reads: { incidents: boolean; arrests: boolean; citations: boolean; cases: boolean }) {
  return [
    ...(reads.incidents
      ? [
          tile('Incidents entered', true, false),
          tile('Violent crime', true, true),
          tile('Property crime (arson included)', true, true),
          tile('Other Group A offenses', true, true),
          tile('Open incidents', false, false),
        ]
      : []),
    ...(reads.arrests ? [tile('Arrests', true, true)] : []),
    ...(reads.citations
      ? [tile('Citations issued', true, true), tile('Issued citations needing correction', false, false)]
      : []),
    ...(reads.cases ? [tile('Open cases', false, true), tile('Open cases with no recent activity', false, true)] : []),
  ];
}

/** What the summary says it leaves out for such a reader, at its usual length. */
export function standInWithheld(reads: { incidents: boolean; arrests: boolean; citations: boolean; cases: boolean }) {
  return [
    !reads.incidents && { what: 'Incidents and offenses', reason: 'needs incident.read' },
    !reads.arrests && { what: 'Arrests', reason: 'needs arrest.read' },
    !reads.citations && { what: 'Citations', reason: 'needs citation.read' },
    !reads.cases && { what: 'Cases', reason: 'needs case.read' },
  ].filter((w) => w !== false);
}

export function TilePlaces({ tiles }: { tiles: readonly StandInTile[] }) {
  return (
    <ul className={styles.tiles} aria-hidden="true">
      {tiles.map((t) => (
        <li key={t.title} className={`${styles.tile} ${styles.tilePending}`}>
          <div className={styles.tileHead}>
            <h3 className={styles.tileTitle}>{t.title}</h3>
            {t.report && (
              <span className={styles.tileLink}>
                <span className={styles.tileLinkText}>Report</span>
              </span>
            )}
          </div>
          <p className={styles.tileValue}>
            <span className={styles.tileFigure}>0</span>
          </p>
          {t.compared ? (
            <ul className={styles.tileComparisons}>
              <li>Prior period: 00</li>
              <li>Same period last year: 00</li>
            </ul>
          ) : (
            <p className={styles.tileNote}>Now, at the time of reading.</p>
          )}
          <div className={styles.howCounted}>
            <div className={styles.howCountedPlace}>How this is counted</div>
          </div>
        </li>
      ))}
    </ul>
  );
}
