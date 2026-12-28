// "The agency's numbers" (Documents/specs/web-home.md): the counts of the last 28 days against the same days last year,
// the offenses of the last twelve months as a line against the twelve before, and which offenses they were. For
// reports.run only, and the two charts for incident.read with it, as the reports themselves ask; every figure is the
// reports' own (numbers.ts), counted over the records this reader may open. A part that counted nothing is left out,
// and so is the whole section when nothing did.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ArrowRight, ArrowUpRight, Minus, RefreshCw, TrendingDown, TrendingUp } from 'lucide-react';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { reportSearchOf } from '../analytics/tiles';
import { BarChart } from '../reports/BarChart';
import { LineChart } from '../reports/builder/LineChart';
import {
  agencyToday,
  hasEarlier,
  hasWholeEarlier,
  homeNumbersKeys,
  homeOffensesQuery,
  homeTiles,
  homeTilesQuery,
  lastTwelveMonths,
  mixOf,
  offensesParameters,
  offensesReport,
  totalOf,
  trendOf,
  type AgainstLastYear,
  type HomeTile,
} from './numbers';
import { useAsked } from './useAsked';
import styles from './home.module.css';

export interface AgencyNumbersProps {
  can: (permission: string) => boolean;
  timeZone: string | undefined;
  clock: string | undefined;
  /**
   * How much of them this person's page has (layout.ts). In brief, three counts and no charts: crimes against persons and
   * property, and open cases for somebody whose page has the case queues, arrests for anybody else. The twelve months of
   * offenses behind the charts are not run then.
   */
  size?: 'full' | 'brief';
  cases?: boolean;
}

const briefTiles = (cases: boolean) => ['offenses-violent', 'offenses-property', cases ? 'cases-open' : 'arrests'];

export function AgencyNumbers({ can, timeZone, clock, size = 'full', cases = false }: AgencyNumbersProps) {
  const client = useQueryClient();
  const tiles = useQuery(homeTilesQuery);
  // The offenses report counts incidents' offenses: without incident.read the server has nothing to run it over.
  const today = agencyToday(timeZone);
  const period = today ? lastTwelveMonths(today) : null;
  const offenses = useAsked(
    homeOffensesQuery(period?.from ?? '', period?.to ?? ''),
    size === 'full' && period !== null && can(Permissions.incidentRead),
  );

  const every = tiles.data ? homeTiles(tiles.data) : [];
  const shown = size === 'brief' ? every.filter((t) => briefTiles(cases).includes(t.key)) : every;
  const trend = offenses.data ? trendOf(offenses.data, offenses.data.metadata?.to ?? today ?? '') : [];
  const mix = offenses.data ? mixOf(offenses.data) : [];
  const total = offenses.data ? totalOf(offenses.data) : null;
  const compared = hasEarlier(trend);
  const against = hasWholeEarlier(trend) ? total?.against?.text : null;
  const counted = shown.some((t) => t.figure !== '0' && t.figure !== 'n/a') || mix.length > 0;
  const loading = tiles.isLoading || offenses.isLoading;
  // Until an agency's figures are first built (a new database), every report is refused rather than answered with
  // zeros (1.21 D34). That is not a fault: the section says the figures are on their way.
  const building = [tiles.error, offenses.error].some(isBuilding);
  const error = [tiles.error, offenses.error].find((e) => e && !isBuilding(e));
  // Nothing counted, nothing loading and nothing failed: an agency with no records yet has no numbers to show.
  if (!counted && !loading && !error && !building) return null;

  // What both answers say of themselves; the charts' own when the counts could not be read, so no figure stands without it.
  const meta = tiles.data?.metadata ?? offenses.data?.metadata;
  const asOf = meta && timeZone ? formatInstant(utcInstant(meta.asOfUtc), timeZone, clock ?? '24h') : null;
  const reading = tiles.isFetching || offenses.isFetching;

  return (
    <section className={styles.section} aria-labelledby="home-numbers-title">
      <div className={styles.numbersHeader}>
        <div className={styles.sectionHeader}>
          <h2 id="home-numbers-title" className={styles.sectionTitle}>
            The agency&rsquo;s numbers
          </h2>
          <p className={styles.muted}>The last 28 days, against the same days last year.</p>
        </div>
        <div className={styles.numbersActions}>
          <Link className={styles.secondaryLink} to="/analytics" search={{}}>
            Analytics
            <ArrowRight aria-hidden="true" />
          </Link>
          <Button
            variant="quiet"
            aria-label="Refresh the numbers"
            isDisabled={reading}
            onPress={() => void client.invalidateQueries({ queryKey: homeNumbersKeys.all })}
          >
            <RefreshCw aria-hidden="true" />
            Refresh
          </Button>
        </div>
      </div>
      {error ? <ProblemMessage error={error} action="Could not load the agency's numbers" /> : null}
      {loading && !counted && (
        <p className={styles.muted} role="status">
          Counting…
        </p>
      )}
      {building && (
        <p className={styles.muted} role="status">
          The agency&rsquo;s figures are being prepared for the first time. Press Refresh in a few minutes.
        </p>
      )}
      {shown.length > 0 && (
        <ul className={styles.numbers}>
          {shown.map((tile) => (
            <NumberTile key={tile.key} tile={tile} />
          ))}
        </ul>
      )}
      {mix.length > 0 && total && period && (
        <div className={styles.charts}>
          <LineChart
            title="Offenses by month"
            subtitle={[`${total.figure} in the last 12 months`, against].filter(Boolean).join('. ')}
            name="Last 12 months"
            points={trend.map((p) => ({ key: p.key, label: p.label, value: p.value, text: p.text }))}
            earlier={compared ? { name: 'The 12 months before', points: trend.map((p) => p.earlier) } : undefined}
          />
          <BarChart
            title="Most reported offenses"
            subtitle="The last 12 months, by how many were reported."
            items={mix}
          />
        </div>
      )}
      <p className={styles.numbersNotes}>
        {(meta?.captions ?? []).map((caption) => (
          <span key={caption}>{caption}</span>
        ))}
        {(tiles.data?.metadata.provisional || offenses.data?.metadata?.provisional) && (
          <span>The newest figures may still change as reports are approved.</span>
        )}
        {asOf && <span>As of {asOf}.</span>}
        {mix.length > 0 && period && (
          <Link
            className="standaloneLink"
            to="/reports/standard/$key"
            params={{ key: offensesReport }}
            search={reportSearchOf(offensesParameters(period.from, period.to))}
          >
            See the offenses report
          </Link>
        )}
      </p>
    </section>
  );
}

/** The server's answer until an agency's report figures are first built (ReportFactsReadiness.BuildingCode). */
const isBuilding = (error: unknown) => error instanceof ApiProblem && error.code === 'report-facts-building';

const directionIcons = {
  up: <TrendingUp aria-hidden="true" />,
  down: <TrendingDown aria-hidden="true" />,
  same: <Minus aria-hidden="true" />,
};

/** How the figure stands against last year: an arrow and words, in the ordinary ink. More crime is not "good" or "bad" here. */
function Against({ against }: { against: AgainstLastYear }) {
  return (
    <p className={styles.numberAgainst}>
      {against.direction && directionIcons[against.direction]}
      {against.text}
    </p>
  );
}

function NumberTile({ tile }: { tile: HomeTile }) {
  const id = `home-number-${tile.key}`;
  return (
    <li className={styles.number} aria-labelledby={id}>
      <h3 id={id} className={styles.numberTitle}>
        {tile.report ? (
          <Link
            to="/reports/standard/$key"
            params={{ key: tile.report.key }}
            search={reportSearchOf(tile.report.parameters)}
          >
            {tile.title}
            <ArrowUpRight aria-hidden="true" />
          </Link>
        ) : (
          tile.title
        )}
      </h3>
      <p className={styles.numberFigure}>{tile.figure}</p>
      {tile.against ? (
        <Against against={tile.against} />
      ) : (
        <p className={styles.numberAgainst}>{tile.now ? 'Now' : 'No figure for last year'}</p>
      )}
    </li>
  );
}
