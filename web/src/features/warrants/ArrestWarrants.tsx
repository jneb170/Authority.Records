// The warrants on an arrestee, on the React arrest form (Documents/specs/1.16-warrants.md, D29 and "PR 6: what other
// tracks' screens call"): once the arrestee is chosen, a warning listing the person's active warrants, cautions first;
// on a finalized arrest, "Serve warrant #n with this arrest" for each warrant the reader may see, for holders of
// warrant.serve (D15: only a finalized arrest of the warrant's subject serves it, and the server checks both); and the
// warrants the arrest has served. A restricted notice (D21) offers no action: its sentence says to contact the warrants
// unit. Shown only to a reader of warrants and names, as the name section is; anyone else sees nothing and nothing is
// asked.
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { resolveLocal, toLocalInput, utcInstant } from '../../time/zonedTime';
import {
  warrantOptionsQuery,
  warrantQuery,
  warrantsServedByQuery,
  type Warrant,
  type WarrantOnName,
  type WarrantOptions,
} from './api';
import { EntryDialog, type Values } from './HistoryActions';
import { AttentionBadges, WarrantStatusBadge } from './WarrantBadges';
import { ActiveWarrant, activeToShow, checkFailed, noWarrantShown, useWarrantsOnName } from './WarrantsOnName';
import styles from './warrants.module.css';

/** What the warning needs of a saved arrest: whether it can serve a warrant now, and the time it was made. */
export interface ArrestForWarrants {
  id: string;
  recordNumber: number;
  /** D15: only a finalized arrest serves a warrant (its arrestee can no longer change). */
  isFinalized: boolean;
  /** The arrestee as saved: a warrant is served only by an arrest of its subject, never a staged change. */
  nameId: string | null | undefined;
  arrestedAtUtc: string | null | undefined;
  /** The arrest's wall-clock time, for an arrest recorded before its instant was kept (#134). */
  arrestedAt?: string | null | undefined;
  arrestedAtTimeUnknown: boolean;
}

/**
 * The service dialog's opening values: by this arrest, at the time of the arrest where it is known. An arrest in the hour
 * the clocks repeat says which of the two it was, so the dialog does not ask what the arrest already knows.
 */
export function servicePreset(arrest: ArrestForWarrants, timeZoneId: string): Values {
  const preset: Values = { method: 'Arrested', arrest: String(arrest.recordNumber) };
  if (arrest.arrestedAtUtc && !arrest.arrestedAtTimeUnknown) {
    const instant = utcInstant(arrest.arrestedAtUtc);
    preset.servedAt = toLocalInput(instant, timeZoneId).slice(0, 16);
    const typed = resolveLocal(preset.servedAt, timeZoneId);
    if (typed?.kind === 'ambiguous')
      preset.servedAtChoice =
        Math.abs(typed.later.instant - instant) < Math.abs(typed.earlier.instant - instant) ? 'later' : 'earlier';
  }
  return preset;
}

/**
 * Whether the arrest was made early enough to have served a warrant issued on `issuedOn` (D15), as the server judges it:
 * its date in UTC (the wall-clock date for an arrest from before #134) no more than a day before the issue date.
 */
export function arrestPrecedesIssue(arrest: ArrestForWarrants, issuedOn: string | null | undefined): boolean {
  const at = arrest.arrestedAtUtc ?? arrest.arrestedAt;
  if (!issuedOn || !at) return false;
  const dayBefore = new Date(`${issuedOn}T00:00:00Z`).getTime() - 86_400_000;
  return new Date(`${at.slice(0, 10)}T00:00:00Z`).getTime() < dayBefore;
}

/** What a screen reader hears once the check is done: never a count of sealed warrants (D21). */
function announcement(shown: number, restricted: boolean, subject: WarrantSubject): string {
  const counted =
    shown === 0 ? '' : `${shown === 1 ? 'An active warrant' : `${shown} active warrants`} on file for the ${subject}.`;
  const notice = restricted ? 'A restricted warrant is on file: contact the warrants unit.' : '';
  return [counted, notice].filter(Boolean).join(' ');
}

/** Who the person is on the screen showing the warning: an arrest's arrestee, or a citation's defendant (classic B6a). */
export type WarrantSubject = 'arrestee' | 'defendant';

export function ArrestWarrants({
  nameId,
  arrest,
  subject = 'arrestee',
}: {
  /** The arrestee on screen: chosen on the new arrest, or the saved one (or one staged in Modify) on the record. */
  nameId: string | null | undefined;
  /** The saved arrest; none on the new arrest form. */
  arrest?: ArrestForWarrants | undefined;
  /** The citation's record shows the warning for its defendant, and serves nothing (no arrest). */
  subject?: WarrantSubject;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: settings, error: settingsError } = useAgencySettings();
  const { canSee, data, error } = useWarrantsOnName(nameId);
  // Only a finalized arrest serves a warrant (D15), and finalizing is never undone: a draft or open one asks nothing.
  const canReadServed = arrest?.isFinalized === true && hasPermission(user, Permissions.warrantRead);
  const served = useQuery({ ...warrantsServedByQuery(arrest?.id ?? ''), enabled: canReadServed });
  const canServe =
    Boolean(arrest) && hasPermission(user, Permissions.warrantServe) && hasPermission(user, Permissions.arrestRead);
  // Serving needs the warrant's own read (its confirmations, for "relied on") and the agency's lists and clock.
  const [opening, setOpening] = useState<string>();
  const [serving, setServing] = useState<{ warrant: Warrant; options: WarrantOptions }>();
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  const headingRef = useRef<HTMLHeadingElement>(null);

  const showWarning = canSee && Boolean(nameId);
  const servedList = served.data ?? [];
  if (!showWarning && servedList.length === 0 && !served.error) return null;
  // D19: a served warrant still recorded as entered in the state file must be cleared there (the server's flag).
  const clearPending = servedList.some((w) => w.attention.includes('state-clear-pending'));

  const active = activeToShow(data);
  const shownCount = active.filter((w) => !w.restricted).length;
  // A warrant is served only by a finalized arrest of its subject, so not while another arrestee is staged.
  const sameArrestee = Boolean(arrest && nameId && arrest.nameId === nameId);
  const finalizedOfPerson = canServe && sameArrestee && arrest?.isFinalized === true;
  const servable = (w: WarrantOnName) =>
    finalizedOfPerson && !w.restricted && Boolean(w.id) && !(arrest && arrestPrecedesIssue(arrest, w.issuedOn));
  // D15, as the server refuses it: an arrest made before the warrant was issued cannot have served it.
  const tooEarly = (w: WarrantOnName) =>
    finalizedOfPerson &&
    !w.restricted &&
    Boolean(w.id) &&
    arrest !== undefined &&
    arrestPrecedesIssue(arrest, w.issuedOn);

  const openService = async (warrantId: string) => {
    if (opening) return;
    setOpening(warrantId);
    setProblem(undefined);
    setMessage(undefined);
    try {
      const [warrant, options] = await Promise.all([
        queryClient.fetchQuery({ ...warrantQuery(warrantId), staleTime: 0 }),
        queryClient.fetchQuery(warrantOptionsQuery()),
      ]);
      setServing({ warrant, options });
    } catch (e) {
      setProblem(e);
    } finally {
      setOpening(undefined);
    }
  };

  return (
    <section className={styles.card} aria-labelledby="arrest-warrants-title">
      <h2 id="arrest-warrants-title" ref={headingRef} tabIndex={-1} className={styles.cardTitle}>
        Warrants on the {subject}
      </h2>
      {message && (
        <StatusMessage kind="success" dismissible onDismiss={() => setMessage(undefined)}>
          {message}
        </StatusMessage>
      )}
      {problem !== undefined && problem !== null && (
        <ProblemMessage error={problem} action="Could not open the warrant" onDismiss={() => setProblem(undefined)} />
      )}
      {showWarning &&
        (error ? (
          <ProblemMessage
            error={error}
            action={`Could not load the ${subject}'s warrants`}
            actions={<strong>{checkFailed}</strong>}
          />
        ) : !data ? (
          <p className={styles.muted}>Checking this agency's warrants on the {subject}…</p>
        ) : active.length === 0 ? (
          <p className={styles.empty}>{noWarrantShown}</p>
        ) : (
          <ul className={styles.onNameList}>
            {active.map((w, i) => (
              <li key={w.id ?? `restricted-${i}`}>
                <ActiveWarrant warrant={w} />
                {tooEarly(w) && (
                  <p className={styles.note}>
                    This arrest was made before warrant #{w.recordNumber} was issued, so it cannot serve it.
                  </p>
                )}
                {servable(w) && w.id && settings && (
                  <div className={styles.serveRow}>
                    <Button
                      variant="primary"
                      isDisabled={opening !== undefined}
                      onPress={() => void openService(w.id as string)}
                    >
                      {/* Each names its warrant: two buttons of the same name would not say which is which. */}
                      {opening === w.id ? 'Opening the warrant…' : `Serve warrant #${w.recordNumber} with this arrest`}
                    </Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        ))}
      {settingsError !== null && settingsError !== undefined && active.some(servable) && (
        <ProblemMessage
          error={settingsError}
          action="Could not load your agency's settings, which serving a warrant needs"
        />
      )}
      {/* Said once, where the reader could serve but the arrest cannot yet (D15). */}
      {showWarning && canServe && sameArrestee && !arrest?.isFinalized && active.some((w) => !w.restricted) && (
        <p className={styles.note}>Once this arrest is finalized, each warrant can be served with it here.</p>
      )}
      {showWarning &&
        !arrest &&
        subject === 'arrestee' &&
        hasPermission(user, Permissions.warrantServe) &&
        active.some((w) => !w.restricted) && (
          <p className={styles.note}>
            Once the arrest is created and finalized, each warrant can be served with it from the arrest&rsquo;s page.
          </p>
        )}
      {/* Read by a screen reader once the check is done: the warning appears below the arrestee, out of the focus path. */}
      {showWarning && (
        <p role="status" className="sr-only">
          {data
            ? active.length === 0
              ? noWarrantShown
              : announcement(shownCount, active.length > shownCount, subject)
            : ''}
        </p>
      )}
      {served.error ? (
        // Never taken for "served none".
        <ProblemMessage error={served.error} action="Could not load the warrants this arrest served" />
      ) : (
        servedList.length > 0 && (
          <>
            <h3 className={styles.subTitle}>Served by this arrest</h3>
            <ul className={styles.list}>
              {servedList.map((w) => (
                <li key={w.id} className={styles.order}>
                  <Link to="/warrants/$warrantId" params={{ warrantId: w.id }}>
                    Warrant #{w.recordNumber}
                  </Link>
                  {w.typeLabel && <span>{w.typeLabel}</span>}
                  <WarrantStatusBadge status={w.status} />
                  <AttentionBadges codes={w.attention} />
                </li>
              ))}
            </ul>
            {clearPending && (
              <p className={styles.warningBox}>
                Recorded as entered in your state&rsquo;s system and NCIC: clear it there now, and record the clear on
                the warrant&rsquo;s page.
              </p>
            )}
          </>
        )
      )}
      {serving && arrest && settings && (
        <ServiceDialog
          arrest={arrest}
          serving={serving}
          settings={settings}
          userId={user.userId}
          onClose={() => setServing(undefined)}
          onDone={() => {
            const sealed = serving.warrant.isSealed;
            setMessage(
              `Warrant #${serving.warrant.recordNumber} is recorded as served by this arrest.` +
                (sealed ? ' It is still sealed: open it to decide whether to unseal it.' : ''),
            );
            setServing(undefined);
            // The button that opened the dialog goes once the warrant reads as served: the heading takes the focus, once
            // the closing dialog has given it back to that button.
            focusAfterDialog(() => headingRef.current);
          }}
        />
      )}
    </section>
  );
}

/**
 * The warrant page's service dialog, opened from the arrest: its method, number, id and time filled in. An arrest in the
 * hour the clocks repeat knows which of the two it was, so the dialog asks with that answer chosen, whatever occurrence
 * the agency would otherwise assume for a time typed by hand.
 */
function ServiceDialog({
  arrest,
  serving,
  settings,
  userId,
  onClose,
  onDone,
}: {
  arrest: ArrestForWarrants;
  serving: { warrant: Warrant; options: WarrantOptions };
  settings: AgencySettings;
  userId: string;
  onClose: () => void;
  onDone: () => void;
}) {
  const preset = servicePreset(arrest, settings.timeZoneId);
  return (
    <EntryDialog
      kind="service"
      warrant={serving.warrant}
      options={serving.options}
      timeZoneId={settings.timeZoneId}
      timeModes={preset.servedAtChoice ? { ...settings, ambiguousLocalTime: 'Ask' } : settings}
      userId={userId}
      canValidate={false}
      recallOnly
      preset={preset}
      // The dialog finds an arrest by its number; this one's id is known, so it is not read again (a View).
      known={[[`arrests:${arrest.recordNumber}`, arrest.id]]}
      onClose={onClose}
      onDone={onDone}
    />
  );
}
