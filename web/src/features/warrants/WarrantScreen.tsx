// One warrant (Documents/specs/1.16-warrants.md, "Screens"): the status sentence first, the cautions in the alert
// style, then the facts, subject, charges, bond, extradition, links, the pack check, the history in date order and the
// state file entries, the lock banner, and the actions the reader's permissions allow. The server works out the status
// and every flag for the agency's today and writes the sentence; the screen only shows them.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { displayNamesQuery } from '../locations/api';
import { createdAdvisoriesKey, warrantByNumberQuery, warrantOptionsQuery, warrantQuery, type Warrant } from './api';
import { HistoryActions } from './HistoryActions';
import { AttentionBadges, WarrantStatusBadge } from './WarrantBadges';
import { WarrantEditor } from './WarrantEditor';
import { alertCodes } from './labels';
import {
  BondAndExtradition,
  Cautions,
  Charges,
  History,
  Links,
  StateFile,
  Subject,
  WarrantFacts,
  historyUserIds,
} from './warrantSections';
import styles from './warrants.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';

export function WarrantScreen({ id }: { id: string }) {
  const user = useCurrentUser();
  const { data: warrant, error } = useQuery(warrantQuery(id));
  // The lock timeout and the agency's zone and clock (the editor and the dialogs wait for them, never guess them).
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: options, error: optionsError } = useQuery(warrantOptionsQuery());
  // Who recorded, served and withdrew, by name: only for a caller who may read the record pages' user names.
  const userIds = warrant ? [...new Set(historyUserIds(warrant))].sort() : [];
  const { data: names } = useQuery({
    ...displayNamesQuery(userIds),
    enabled: hasPermission(user, Permissions.recordsRead) && userIds.length > 0,
  });

  // What the create answered (a possible duplicate), shown once on the page the new warrant opens on: taken when the
  // page opens and dropped from the cache, so a later visit does not show it again.
  const queryClient = useQueryClient();
  const [created] = useState(() => queryClient.getQueryData<Warrant['advisories']>(createdAdvisoriesKey(id)));
  useEffect(() => {
    queryClient.removeQueries({ queryKey: createdAdvisoriesKey(id), exact: true });
  }, [queryClient, id]);

  useEffect(() => {
    document.title = warrant ? `Warrant #${warrant.recordNumber} — Authority Records` : 'Warrant — Authority Records';
  }, [warrant]);

  if (error instanceof ApiProblem && error.code === ProblemCodes.notFound) return <WarrantNotFound />;
  // A failed read again (offline, a server error, on focus) keeps the warrant on screen, with any unsaved correction; a
  // first load shows the error, and so does a refusal (401, 403): the server decides who may see the record. As the
  // name page does (NameScreen).
  const refused = error instanceof ApiProblem && (error.status === 401 || error.status === 403);
  if (error && (!warrant || refused)) return <ProblemMessage error={error} action="Could not load the warrant" />;
  if (settingsError && !settings)
    return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (optionsError && !options)
    return <ProblemMessage error={optionsError} action="Could not load the warrant's lists" />;
  if (!warrant || !settings || !options) return <p aria-busy="true">Loading the warrant…</p>;

  const clock = { timeZoneId: settings.timeZoneId, timeDisplayFormat: settings.timeDisplayFormat };
  const facts = (
    <>
      <WarrantFacts warrant={warrant} />
      <Subject warrant={warrant} />
      <Charges warrant={warrant} />
      <BondAndExtradition warrant={warrant} />
    </>
  );

  return (
    <>
      <PageHeader
        eyebrow="Warrant"
        pin={{ recordType: 'Warrant', recordId: warrant.id }}
        title={`Warrant #${warrant.recordNumber}`}
        meta={[warrant.typeLabel, warrant.isSealed ? 'Sealed' : null].filter(Boolean).join(' · ') || undefined}
      />
      <div className={styles.stack}>
        {error ? (
          <StatusMessage kind="warning">
            Could not read the warrant again, so this is what was read last: it may be out of date. Confirm it before
            acting, and try again shortly.
          </StatusMessage>
        ) : null}
        <StatusCard warrant={warrant} created={created} />
        <Cautions warrant={warrant} />
        {/* Keyed by the warrant: nothing typed or asked for on one warrant carries over to the next. */}
        <WarrantEditor key={warrant.id} warrant={warrant} settings={settings} options={options} view={facts} />
        <Links warrant={warrant} />
        <History warrant={warrant} names={names} clock={clock} />
        <StateFile warrant={warrant} names={names} />
        <HistoryActions warrant={warrant} options={options} timeZoneId={settings.timeZoneId} timeModes={settings} />
      </div>
    </>
  );
}

/** The status sentence first (D5 and the flags), in the alert style when it says not to act on the warrant. */
export function StatusCard({
  warrant,
  created = [],
}: {
  warrant: Warrant;
  created?: Warrant['advisories'] | undefined;
}) {
  const advisories = [...created, ...warrant.advisories.filter((a) => !created.some((c) => c.code === a.code))];
  const doNotAct = warrant.attention.some((c) => alertCodes.has(c));
  return (
    <section className={styles.card} aria-labelledby="warrant-status">
      <h2 id="warrant-status" className={styles.cardTitle}>
        Status
      </h2>
      <p className={styles.order}>
        <WarrantStatusBadge status={warrant.status} />
        <AttentionBadges codes={warrant.attention} />
      </p>
      <p className={doNotAct ? `${styles.sentence} ${styles.cautions}` : styles.sentence}>{warrant.statusSentence}</p>
      {warrant.isSealed && warrant.sealedReason && <p className={styles.note}>Sealed: {warrant.sealedReason}</p>}
      {advisories.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Check</h3>
          <ul className={styles.advisories}>
            {advisories.map((a) => (
              <li key={a.code}>{a.message}</li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

/** A warrant by its record number (the audit log and the command palette link this way): opens it by id. */
export function WarrantByNumberScreen({ recordNumber }: { recordNumber: string }) {
  const n = /^\d{1,15}$/.test(recordNumber) ? Number(recordNumber) : NaN;
  const { data, error } = useQuery({ ...warrantByNumberQuery(n), enabled: Number.isSafeInteger(n) });
  const navigate = useNavigate();
  useEffect(() => {
    if (data) void navigate({ to: '/warrants/$warrantId', params: { warrantId: data.id }, replace: true });
  }, [data, navigate]);
  if (!Number.isSafeInteger(n) || (error instanceof ApiProblem && error.code === ProblemCodes.notFound))
    return <WarrantNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the warrant" />;
  return <p aria-busy="true">Loading the warrant…</p>;
}

/** Another agency's warrant, a deleted or sealed one the reader may not see, or none: the API tells them apart for nobody. */
function WarrantNotFound() {
  useEffect(() => {
    document.title = 'Warrant not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Warrants"
        title="Warrant not found"
        meta="There is no warrant at this address that you can see."
      />
      <OtherAgencyHint />
    </>
  );
}
