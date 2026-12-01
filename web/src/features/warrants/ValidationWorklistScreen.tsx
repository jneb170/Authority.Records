// The validation worklist (Documents/specs/1.16-warrants.md, D18): the active warrants this agency enters whose
// validation is overdue or falls due within the window the reader picks (30 days by default), the oldest received
// first, each with a Validate action. The server decides which warrants are due (validationDueWithinDays) by the
// agency's calendar and settings; the window is in the URL. A list of cards rather than a table: each row has its own
// action, which a row that is a link could not hold.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField } from '../../components/fields';
import { warrantListQuery, warrantOptionsQuery, warrantQuery, type Warrant, type WarrantListItem } from './api';
import { EntryDialog } from './HistoryActions';
import { AttentionBadges, CautionBadges } from './WarrantBadges';
import { subjectText } from './WarrantListScreen';
import { windows, worklistParams, type WorklistSearch } from './listSearch';
import styles from './warrants.module.css';

const windowLabel = (days: number) => (days === 0 ? 'Overdue or due today' : `Due within ${days} days`);

export function ValidationWorklistScreen({ search }: { search: WorklistSearch }) {
  const navigate = useNavigate({ from: '/warrants/validation' });
  const params = worklistParams(search);
  const user = useCurrentUser();
  const { data: page, error, isFetching } = useQuery(warrantListQuery(params));
  const { data: settings } = useAgencySettings();
  const { data: options } = useQuery(warrantOptionsQuery());
  const queryClient = useQueryClient();
  const canValidate = hasPermission(user, Permissions.warrantValidate);
  const [validating, setValidating] = useState<Warrant>();
  const [opening, setOpening] = useState<string>();
  const [openError, setOpenError] = useState<unknown>();
  const [message, setMessage] = useState<string>();

  useEffect(() => {
    document.title = 'Warrant validation worklist — Authority Records';
  }, []);

  const update = (change: Partial<WorklistSearch>) =>
    void navigate({ search: (prev: Partial<WorklistSearch>) => ({ ...prev, ...change }) });

  /**
   * The dialog needs the warrant as it stands: read it (a View in the access audit, as opening it would be). One warrant
   * opens at a time: every Validate waits while one is opening or open, and an answer that comes after another warrant
   * was asked for is dropped, so a dialog never shows, nor records against, a warrant other than the one it opened on.
   */
  const asked = useRef<string | undefined>(undefined);
  const validate = async (row: WarrantListItem) => {
    if (asked.current !== undefined || validating) return;
    asked.current = row.id;
    setOpening(row.id);
    setOpenError(undefined);
    try {
      const warrant = await queryClient.fetchQuery(warrantQuery(row.id));
      if (asked.current === row.id) setValidating(warrant);
    } catch (e) {
      if (asked.current === row.id) setOpenError(e);
    } finally {
      if (asked.current === row.id) asked.current = undefined;
      setOpening(undefined);
    }
  };

  const items = page?.items ?? [];
  return (
    <>
      <PageHeader
        eyebrow="Warrants"
        title="Validation worklist"
        meta={
          page
            ? `${page.totalCount.toLocaleString()} warrants · ${windowLabel(params.dueWithin ?? 30).toLowerCase()}`
            : undefined
        }
      />
      <p className={styles.note}>
        Active warrants this agency enters in the state file whose validation is due, by the agency's validation
        settings. Contact the court, its clerk or the prosecutor, then record what they said.{' '}
        <Link to="/warrants" search={{}}>
          All warrants
        </Link>
      </p>
      <form className={styles.filters} aria-label="Worklist window" onSubmit={(e) => e.preventDefault()}>
        <SelectField
          label="Window"
          options={windows.map((d) => ({ id: String(d), label: windowLabel(d) }))}
          selectedKey={String(params.dueWithin ?? 30)}
          onSelectionChange={(d) => update({ within: Number(d), page: 1 })}
        />
      </form>
      {message && (
        <StatusMessage kind="success" dismissible onDismiss={() => setMessage(undefined)}>
          {message}
        </StatusMessage>
      )}
      {openError !== undefined && (
        <ProblemMessage
          error={openError}
          action="Could not open the warrant"
          onDismiss={() => setOpenError(undefined)}
        />
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load the worklist" />
      ) : (
        <div className={styles.listCard} aria-busy={isFetching}>
          {items.length === 0 && !isFetching ? (
            <p className={styles.empty}>No warrant's validation is due in this window.</p>
          ) : (
            <ul className={styles.list} aria-label="Warrants due for validation">
              {items.map((w) => (
                <li key={w.id} className={styles.card}>
                  <p className={styles.order}>
                    <Link to="/warrants/$warrantId" params={{ warrantId: w.id }}>
                      <strong>Warrant #{w.recordNumber}</strong>
                    </Link>
                    <span className={styles.mono}>{w.warrantNumber}</span>
                    <span>{w.typeLabel}</span>
                    <span>{subjectText(w)}</span>
                  </p>
                  <p className={styles.order}>
                    <span>
                      Validation due <strong>{w.validationDueOn}</strong>
                      {w.attention.includes('validation-overdue') && ' (overdue)'}
                    </span>
                    <span className={styles.muted}>Received {w.receivedOn}</span>
                    <CautionBadges cautions={w.cautions} />
                    <AttentionBadges codes={w.attention} />
                  </p>
                  {canValidate && (
                    <div className={styles.actions}>
                      <Button
                        variant="secondary"
                        // The dialog needs the agency's zone and the lists: until they load, Validate would open nothing.
                        isDisabled={opening !== undefined || validating !== undefined || !settings || !options}
                        onPress={() => void validate(w)}
                        aria-label={`Validate warrant #${w.recordNumber}`}
                      >
                        Validate
                      </Button>
                    </div>
                  )}
                </li>
              ))}
            </ul>
          )}
          {page && (
            <Pager
              label="Worklist pages"
              page={page.pageNumber}
              pageSize={page.pageSize}
              totalCount={page.totalCount}
              onPageChange={(p) => update({ page: p })}
              onPageSizeChange={(size) => update({ size, page: 1 })}
            />
          )}
        </div>
      )}
      {validating && settings && options && (
        <EntryDialog
          kind="validation"
          warrant={validating}
          options={options}
          timeZoneId={settings.timeZoneId}
          timeModes={settings}
          userId={user.userId}
          canValidate={canValidate}
          recallOnly
          onClose={() => setValidating(undefined)}
          onDone={() => {
            setMessage(`Validation of warrant #${validating.recordNumber} recorded.`);
            setValidating(undefined);
          }}
        />
      )}
    </>
  );
}
