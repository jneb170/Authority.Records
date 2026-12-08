// Prepare the media blotter (D38 to D40; spec "UI (React)", /app/reports/public/blotter): one agency-local day, today or earlier
// (yesterday unless the link says otherwise, as a correction's does). Prepare builds it on the server, which leaves out,
// reduces and holds rows by its rules and records who prepared it (audited as a List naming every record on it); the
// prepared blotter opens with what each row prints and the rows held for a decision. Nothing is prepared until Prepare is
// pressed.
import { useEffect, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { ArrowLeft, FilePlus2 } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { mediaBlotter, prepareBlotter, seedPrepared } from './api';
import { dayBefore, todayIn } from './periods';
import type { BlotterSearch } from './publicSearch';
import styles from '../reports.module.css';

export function PrepareBlotterScreen({ search }: { search: BlotterSearch }) {
  const { data: settings, error: settingsError } = useAgencySettings();
  useEffect(() => {
    document.title = 'Prepare the media blotter — Authority Records';
  }, []);
  return (
    <>
      <PageHeader eyebrow="Public outputs" title="Prepare the media blotter" meta="One day, as the public may see it" />
      <p>
        <Link to="/reports/public" className={styles.backLink}>
          <ArrowLeft aria-hidden="true" />
          Public outputs
        </Link>
      </p>
      <p className={styles.note}>
        The blotter lists the reports approved that day with a Group A offense that is not unfounded, and the custodial
        arrests made that day. A juvenile&apos;s or a sensitive record is left out; a sexual, family violence, hate
        crime or child-victim offense prints only as the kind of crime and the date; a row about someone whose age is
        not known is held for you to decide. Locations are cut to the hundred block, or to the area where the agency
        chooses. No name ever prints.
      </p>
      {settingsError !== undefined && settingsError !== null ? (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      ) : !settings ? (
        <p role="status">Loading…</p>
      ) : (
        <BlotterForm search={search} today={todayIn(settings.timeZoneId)} />
      )}
    </>
  );
}

function BlotterForm({ search, today }: { search: BlotterSearch; today: string }) {
  const navigate = useNavigate();
  const client = useQueryClient();
  const [date, setDate] = useState(search.date ?? dayBefore(today));
  const [error, setError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    // Neither pending nor disabled while it works: it navigates away when done, and React Aria's pending announcement would
    // be left naming a button that no longer exists, while a disabled button would drop the keyboard focus.
    if (busy) return;
    setProblem(undefined);
    if (!date) return setError('Enter the day.');
    if (date > today) return setError('Choose today or an earlier day.');
    setError(undefined);
    setBusy(true);
    try {
      const blotter = await prepareBlotter({ date });
      seedPrepared(client, { kind: mediaBlotter, blotter, statistics: null }, blotter.id);
      void navigate({ to: '/reports/public/prepared/$id', params: { id: blotter.id } });
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };
  return (
    <>
      <form className={styles.filters} onSubmit={(e) => void submit(e)} aria-label="The blotter's day">
        <div className={styles.filterGrid}>
          <TextField
            label="Day"
            type="date"
            isRequired
            description="On the agency's calendar: today or earlier."
            error={error}
            value={date}
            onChange={setDate}
          />
        </div>
        <div className={styles.filterActions}>
          <Button type="submit" variant="primary">
            <FilePlus2 aria-hidden="true" />
            {busy ? 'Preparing…' : 'Prepare'}
          </Button>
          <span role="status" className="sr-only">
            {busy ? 'Preparing the blotter…' : ''}
          </span>
        </div>
      </form>
      {problem !== undefined && <ProblemMessage error={problem} action="Could not prepare the blotter" />}
    </>
  );
}
