// Prepare public statistics (D41, D43; spec "UI (React)", /app/reports/public): a table from the fixed catalogue for one
// whole calendar period that has ended (a demographic table only for a year). The server refuses a period whose media
// blotters have not all closed (public-output-period-open) and says why; it counts what the agency's NIBRS submission
// counts and withholds small numbers. Prepare is audited as a Report; nothing is prepared until it is pressed.
import { useEffect, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { ArrowLeft, FilePlus2 } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { Button } from '../../../components/Button';
import { SelectField } from '../../../components/fields';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import {
  prepareStatistics,
  publicStatistics,
  publicTablesQuery,
  seedPrepared,
  type PublicTableDefinition,
} from './api';
import { offeredPeriods, periodKindLabels, todayIn, type PeriodKind } from './periods';
import type { StatisticsSearch } from './publicSearch';
import styles from '../reports.module.css';

/** How many ended periods of each kind the form offers. */
const offered: Record<PeriodKind, number> = { Month: 24, Quarter: 12, Year: 10 };

export function PrepareStatisticsScreen({ search }: { search: StatisticsSearch }) {
  const { data: settings, error: settingsError } = useAgencySettings();
  const tables = useQuery(publicTablesQuery);
  useEffect(() => {
    document.title = 'Prepare public statistics — Authority Records';
  }, []);
  const error = settingsError ?? tables.error;
  return (
    <>
      <PageHeader
        eyebrow="Public outputs"
        title="Prepare public statistics"
        meta="A table from the fixed catalogue, for a period that has ended"
      />
      <p>
        <Link to="/reports/public" className={styles.backLink}>
          <ArrowLeft aria-hidden="true" />
          Public outputs
        </Link>
      </p>
      <p className={styles.note}>
        The figures count what the agency reports to NIBRS and name no record. Small numbers print as &quot;fewer
        than&quot; the agency&apos;s smallest count, and the figures that would give them back are withheld. A period
        can be prepared once its media blotters have all closed.
      </p>
      {error !== undefined && error !== null ? (
        <ProblemMessage error={error} action="Could not load the public tables" />
      ) : !settings || !tables.data ? (
        <p role="status">Loading…</p>
      ) : !tables.data[0] ? (
        <p className={styles.note}>Your agency offers no public table: each reads a module that is switched off.</p>
      ) : (
        <StatisticsForm
          search={search}
          today={todayIn(settings.timeZoneId)}
          tables={tables.data}
          first={tables.data[0]}
        />
      )}
    </>
  );
}

function StatisticsForm({
  search,
  today,
  tables,
  first,
}: {
  search: StatisticsSearch;
  today: string;
  tables: PublicTableDefinition[];
  first: PublicTableDefinition;
}) {
  const navigate = useNavigate();
  const client = useQueryClient();
  const [tableKey, setTableKey] = useState(search.table ?? first.key);
  const table = tables.find((t) => t.key === tableKey) ?? first;
  const kinds = table.periods.filter((p): p is PeriodKind => p in offered);
  const [chosenKind, setKind] = useState<PeriodKind | undefined>(search.period);
  const kind: PeriodKind = chosenKind && kinds.includes(chosenKind) ? chosenKind : (kinds[0] ?? 'Year');
  const periods = offeredPeriods(kind, today, offered[kind], kind === search.period ? search.start : undefined);
  const [chosenStart, setStart] = useState<string | undefined>(search.start);
  const start = periods.find((p) => p.start === chosenStart)?.start ?? periods[0]?.start ?? '';
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    // Neither pending nor disabled while it works: it navigates away when done, and React Aria's pending announcement would
    // be left naming a button that no longer exists, while a disabled button would drop the keyboard focus.
    if (busy) return;
    setProblem(undefined);
    setBusy(true);
    try {
      const statistics = await prepareStatistics({ table: table.key, period: kind, start });
      seedPrepared(client, { kind: publicStatistics, blotter: null, statistics }, statistics.id);
      void navigate({ to: '/reports/public/prepared/$id', params: { id: statistics.id } });
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <form className={styles.filters} onSubmit={(e) => void submit(e)} aria-label="The table and its period">
        <div className={styles.filterGrid}>
          <SelectField
            label="Table"
            isRequired
            options={tables.map((t) => ({ id: t.key, label: t.title }))}
            selectedKey={table.key}
            onSelectionChange={setTableKey}
            description={table.demographic ? 'Agency-wide, for a calendar year only.' : undefined}
          />
          <SelectField
            label="For"
            isRequired
            options={kinds.map((k) => ({ id: k, label: periodKindLabels[k] ?? k }))}
            selectedKey={kind}
            onSelectionChange={(k) => setKind(k as PeriodKind)}
          />
          <SelectField
            label="Period"
            isRequired
            options={periods.map((p) => ({ id: p.start, label: p.label }))}
            selectedKey={start}
            onSelectionChange={setStart}
            description="Periods that have ended, on the agency's calendar."
          />
        </div>
        <div className={styles.filterActions}>
          <Button type="submit" variant="primary">
            <FilePlus2 aria-hidden="true" />
            {busy ? 'Preparing…' : 'Prepare'}
          </Button>
          <span role="status" className="sr-only">
            {busy ? 'Preparing the table…' : ''}
          </span>
        </div>
      </form>
      {problem !== undefined && <ProblemMessage error={problem} action="Could not prepare the table" />}
      <section aria-labelledby="public-table-counting">
        <h2 id="public-table-counting" className={styles.sectionTitle}>
          How this table counts
        </h2>
        <p className={styles.note}>{table.counting}</p>
      </section>
    </>
  );
}
