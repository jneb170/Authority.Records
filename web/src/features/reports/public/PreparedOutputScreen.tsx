// A prepared public output (D38 to D43; spec "UI (React)": prepare, decide held rows, issue by a second person): the media
// blotter's rows or the table's figures exactly as they will print, then Issue for whoever the server says may issue it
// (mayIssue: reports.public, the reads the output needs, and, under the agency's default separation, not the person who
// prepared it or decided a held row). A blotter's held rows are decided by preparing it again with the decisions, which
// makes a new prepared output whose preparer is the one who decided. Every value shown is the server's: a row prints what
// `printed` says, a figure what `shown` says ("fewer than 5", "withheld"), and nothing is recomputed here.
//
// Reading it is audited (a view naming the blotter's records), so it is read once: a prepare's own answer is already in
// the cache, with the count left out that only the preparer sees (D40).
import { useEffect, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { ArrowLeft, FilePlus2, Send } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { ApiProblem } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../../components/DataTable';
import { CheckboxField } from '../../../components/fields';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { formatDate, formatPeriod } from '../format';
import { recordHref } from '../recordLinks';
import '../builder/notice';
import {
  issueOutput,
  issuedStatus,
  markIssued,
  mediaBlotter,
  prepareBlotter,
  preparedQuery,
  seedPrepared,
  type BlotterRow,
  type PreparedBlotter,
  type PreparedStatistics,
  type PublicTable,
} from './api';
import { periodLabel } from './periods';
import styles from '../reports.module.css';
import own from './public.module.css';

export function PreparedOutputScreen({ id }: { id: string }) {
  const { data, error } = useQuery(preparedQuery(id));
  const { data: settings } = useAgencySettings();
  const blotter = data?.blotter ?? undefined;
  const statistics = data?.statistics ?? undefined;
  const title = blotter
    ? `Media blotter, ${formatDate(blotter.date)}`
    : statistics
      ? `${statistics.table.title}, ${periodLabel(statistics.table.period, statistics.table.from)}`
      : 'Prepared output';
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  const prepared = blotter ?? statistics;
  const at = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  return (
    <>
      <PageHeader
        eyebrow="Public outputs"
        title={title}
        meta={
          prepared &&
          `${prepared.status === issuedStatus ? 'Issued' : 'Waiting for issue'} · prepared ${at(prepared.preparedAtUtc)} by ${
            prepared.preparedBy ?? 'a former user'
          }`
        }
      />
      <p>
        <Link to="/reports/public" className={styles.backLink}>
          <ArrowLeft aria-hidden="true" />
          Public outputs
        </Link>
      </p>
      {error ? (
        <ProblemMessage error={error} action="Could not open the prepared output" />
      ) : !data ? (
        <p role="status">Loading the prepared output…</p>
      ) : (
        <>
          {blotter && <BlotterView blotter={blotter} />}
          {statistics && <TableView table={statistics.table} />}
          {prepared && (
            <IssuePanel id={id} prepared={prepared} kind={data.kind} blotter={blotter} statistics={statistics} />
          )}
        </>
      )}
    </>
  );
}

// ----- The blotter --------------------------------------------------------------------------------------------------

const treatmentText: Record<string, string> = {
  Full: 'Prints in full',
  Reduced: 'Prints reduced',
  Held: 'Held',
  LeftOut: 'Left out',
};

const notPrinted = <span className={styles.none}>Not printed</span>;

function BlotterView({ blotter }: { blotter: PreparedBlotter }) {
  const columns: DataColumn<BlotterRow>[] = [
    {
      id: 'record',
      header: 'Record',
      isRowHeader: true,
      phone: 'title',
      cell: (r) => (
        <span className={styles.recordLink}>
          {r.printed.kind} {r.reference}
        </span>
      ),
    },
    {
      id: 'treatment',
      header: 'On the blotter',
      phone: 'badge',
      cell: (r) => treatmentText[r.treatment] ?? r.treatment,
    },
    { id: 'number', header: 'Number printed', cell: (r) => r.printed.number ?? notPrinted },
    { id: 'when', header: 'When', cell: (r) => r.printed.when },
    { id: 'what', header: 'What', cell: (r) => r.printed.what },
    { id: 'where', header: 'Where', cell: (r) => r.printed.where ?? notPrinted },
    { id: 'status', header: 'Status', cell: (r) => r.printed.status ?? notPrinted },
    { id: 'linked', header: 'Linked incident', cell: (r) => r.printed.linkedIncident ?? notPrinted },
  ];
  return (
    <>
      <section aria-label="About this blotter" className={styles.runFacts}>
        {blotter.leftOut !== null && blotter.leftOut !== undefined && (
          <p className={styles.caption}>
            {blotter.leftOut.toLocaleString()} {blotter.leftOut === 1 ? 'record was' : 'records were'} left out (a
            juvenile&apos;s or a sensitive record). This count is for you, the preparer: it is not printed.
          </p>
        )}
        {blotter.held > 0 && (
          <StatusMessage
            kind="warning"
            title={`${blotter.held.toLocaleString()} held ${blotter.held === 1 ? 'row' : 'rows'} to decide`}
          >
            A row about someone whose age is not known, or whose protections could not be read, prints only once you
            decide it below. It cannot be issued until then.
          </StatusMessage>
        )}
        {blotter.marking && <p className={styles.caption}>Marked on every page: {blotter.marking}</p>}
        <ul className={styles.facts}>
          {blotter.notes.map((n) => (
            <li key={n}>{n}</li>
          ))}
        </ul>
      </section>
      <section aria-labelledby="blotter-rows" className={styles.dailySection}>
        <h2 id="blotter-rows" className={styles.sectionTitle}>
          What each row prints <span className={styles.count}>({blotter.entries.toLocaleString()} printed)</span>
        </h2>
        <p className={styles.note}>
          The record is named here for you and the issuer only. The blotter prints the other columns, and only where
          they say so.
        </p>
        <div className={styles.listCard}>
          <DataTable
            label="What each row prints"
            columns={columns}
            rows={blotter.rows}
            rowKey={(r) => r.key}
            rowHref={(r) => recordHref(r.recordType, r.recordId) ?? ''}
            empty="No report was approved, and no custodial arrest made, that day."
          />
        </div>
      </section>
      {blotter.status !== issuedStatus && blotter.rows.some(decidable) && <HeldRows blotter={blotter} />}
    </>
  );
}

/** A row with a decision on it: held, left out, or with ages confirmed. */
const decidable = (r: BlotterRow) => r.treatment === 'Held' || r.treatment === 'LeftOut' || r.heldPeople.length > 0;

function HeldRows({ blotter }: { blotter: PreparedBlotter }) {
  const navigate = useNavigate();
  const client = useQueryClient();
  const rows = blotter.rows.filter(decidable);
  const [confirmed, setConfirmed] = useState(
    () => new Set(rows.flatMap((r) => r.heldPeople.filter((p) => p.confirmed).map((p) => p.key))),
  );
  const [leftOut, setLeftOut] = useState(
    () => new Set(rows.filter((r) => r.treatment === 'LeftOut').map((r) => r.key)),
  );
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const toggle = (set: Set<string>, key: string, on: boolean) => {
    const next = new Set(set);
    if (on) next.add(key);
    else next.delete(key);
    return next;
  };
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    // Neither pending nor disabled while it works: it navigates away when done, and React Aria's pending announcement would
    // be left naming a button that no longer exists, while a disabled button would drop the keyboard focus.
    if (busy) return;
    setProblem(undefined);
    setBusy(true);
    try {
      const kept = rows.filter((r) => !leftOut.has(r.key));
      const next = await prepareBlotter({
        date: blotter.date,
        confirmedAges: kept.flatMap((r) => r.heldPeople.map((p) => p.key)).filter((k) => confirmed.has(k)),
        leftOutRows: [...leftOut],
      });
      seedPrepared(client, { kind: mediaBlotter, blotter: next, statistics: null }, next.id);
      void navigate({ to: '/reports/public/prepared/$id', params: { id: next.id } });
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };
  return (
    <section aria-labelledby="blotter-held" className={styles.dailySection}>
      <h2 id="blotter-held" className={styles.sectionTitle}>
        Held rows
      </h2>
      <p className={styles.note}>
        Confirm each person was not under the age at the time, or leave the row out. Preparing again records these
        decisions as yours, with when; under the agency&apos;s separation of duties, someone else then issues it.
      </p>
      <form onSubmit={(e) => void submit(e)} aria-label="Decide the held rows" className={styles.filters}>
        {rows.map((r) => {
          const out = leftOut.has(r.key);
          return (
            <fieldset key={r.key} className={own.heldRow}>
              <legend className={own.heldLegend}>
                {r.printed.kind} {r.reference}
              </legend>
              {r.unreadable && (
                <p className={styles.note}>Its protections could not be read, so it can only be left out.</p>
              )}
              {r.heldPeople.map((p) => (
                <CheckboxField
                  key={p.key}
                  label={`${p.label}: not under the age at the time`}
                  isSelected={confirmed.has(p.key)}
                  isDisabled={out}
                  onChange={(on) => setConfirmed((s) => toggle(s, p.key, on))}
                />
              ))}
              <CheckboxField
                label="Leave this row out"
                isSelected={out}
                onChange={(on) => setLeftOut((s) => toggle(s, r.key, on))}
              />
            </fieldset>
          );
        })}
        <div className={styles.filterActions}>
          <Button type="submit" variant="primary">
            <FilePlus2 aria-hidden="true" />
            {busy ? 'Preparing…' : 'Prepare again with these decisions'}
          </Button>
          <span role="status" className="sr-only">
            {busy ? 'Preparing the blotter again…' : ''}
          </span>
        </div>
      </form>
      {problem !== undefined && <ProblemMessage error={problem} action="Could not prepare the blotter again" />}
    </section>
  );
}

// ----- A public table -----------------------------------------------------------------------------------------------

function TableView({ table }: { table: PublicTable }) {
  const rows = [...table.rows, ...(table.total ? [table.total] : [])];
  return (
    <>
      <section aria-label="About this table" className={styles.runFacts}>
        <p className={styles.period}>
          {table.unit}, {formatPeriod(table.from, table.to)}
        </p>
        {table.marking && <p className={styles.caption}>Marked on every page: {table.marking}</p>}
        <ul className={styles.facts}>
          {table.notes.map((n) => (
            <li key={n}>{n}</li>
          ))}
        </ul>
      </section>
      {/* A wide table scrolls inside its own region, which takes the focus so a keyboard can scroll it. */}
      {/* eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable region must be focusable (WCAG 2.1.1) */}
      <div className={styles.tableScroll} role="region" aria-label={table.title} tabIndex={0}>
        <table className={styles.table}>
          <caption className={styles.tableCaption}>{table.title}</caption>
          <thead>
            <tr>
              <th scope="col">{table.rowHeading}</th>
              {table.columns.map((c) => (
                <th scope="col" key={c.key} className={styles.numeric}>
                  {c.label}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row, i) => {
              const isTotal = table.total !== null && table.total !== undefined && i === rows.length - 1;
              return (
                <tr key={isTotal ? '\u0000total' : row.key} className={isTotal ? styles.totalRow : undefined}>
                  <th scope="row">{row.label}</th>
                  {table.columns.map((c) => {
                    const cell = row.cells.find((x) => x.column === c.key);
                    return (
                      <td
                        key={c.key}
                        className={`${styles.numeric} ${cell && cell.suppression !== 'None' ? own.withheld : ''}`}
                      >
                        {cell ? cell.shown : <span className={styles.none}>—</span>}
                      </td>
                    );
                  })}
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
      <section aria-labelledby="table-counting">
        <h2 id="table-counting" className={styles.sectionTitle}>
          How this table counts
        </h2>
        <p className={styles.note}>{table.counting}</p>
      </section>
    </>
  );
}

// ----- Issue --------------------------------------------------------------------------------------------------------

function IssuePanel({
  id,
  prepared,
  kind,
  blotter,
  statistics,
}: {
  id: string;
  prepared: PreparedBlotter | PreparedStatistics;
  kind: string;
  blotter: PreparedBlotter | undefined;
  statistics: PreparedStatistics | undefined;
}) {
  const navigate = useNavigate();
  const client = useQueryClient();
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const issue = async () => {
    setAsking(false);
    if (busy) return;
    setProblem(undefined);
    setBusy(true);
    try {
      const issued = await issueOutput(id, prepared.version);
      markIssued(client, id);
      void navigate({
        to: '/reports/public',
        state: {
          reportNotice: `Issued as ${issued.outputNumber}${issued.replacesId ? ', replacing the earlier issue' : ''}. Its file is stored as it left.`,
        },
      });
    } catch (err) {
      setProblem(err);
      setBusy(false);
    }
  };
  // Prepared again from the same day, or the same table and period: what to do once it changed, or for a correction.
  const again =
    kind === mediaBlotter && blotter ? (
      <Link to="/reports/public/blotter" search={{ date: blotter.date }} className={styles.inlineLink}>
        Prepare it again
      </Link>
    ) : statistics ? (
      <Link
        to="/reports/public/statistics"
        search={{
          table: statistics.table.table,
          period: statistics.table.period as 'Month' | 'Quarter' | 'Year',
          start: statistics.table.from,
        }}
        className={styles.inlineLink}
      >
        Prepare it again
      </Link>
    ) : null;

  return (
    <section aria-labelledby="public-issue" className={styles.dailySection}>
      <h2 id="public-issue" className={styles.sectionTitle}>
        Issue
      </h2>
      {prepared.status === issuedStatus ? (
        <StatusMessage kind="info" title="Issued">
          It left the agency and cannot be recalled. Its file is in the <Link to="/reports/public">issued list</Link>; a
          correction is a new issue, which replaces it.
        </StatusMessage>
      ) : prepared.mayIssue ? (
        <>
          <p className={styles.note}>
            Read it through first. Issuing builds it again, refuses if anything changed since it was prepared, and
            stores the PDF exactly as it leaves.
          </p>
          <Button variant="primary" onPress={() => !busy && setAsking(true)}>
            <Send aria-hidden="true" />
            {busy ? 'Issuing…' : 'Issue'}
          </Button>
          <span role="status" className="sr-only">
            {busy ? 'Issuing…' : ''}
          </span>
        </>
      ) : (
        <p className={styles.note}>
          {blotter && blotter.held > 0
            ? 'It cannot be issued while a held row is undecided.'
            : 'You may not issue it. Under the agency’s separation of duties, the person who prepared it or decided its held rows does not issue it; issuing also needs the permissions its preparer needs.'}
        </p>
      )}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not issue it"
          actions={problem instanceof ApiProblem && problem.code === 'public-output-changed' ? again : undefined}
        />
      )}
      <ConfirmDialog
        isOpen={asking}
        title="Issue this output?"
        confirmLabel="Issue"
        onConfirm={() => void issue()}
        onCancel={() => setAsking(false)}
      >
        <p className={own.dialogText}>
          It leaves the agency and cannot be recalled. A mistake is corrected only by a new issue, marked as replacing
          this one.
        </p>
      </ConfirmDialog>
    </section>
  );
}
