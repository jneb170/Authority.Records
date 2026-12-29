// The in-app alert of the interface engine (roadmap 1G.0 PR 9): the live connections with a problem that has lasted the
// agency's minutes, and those whose automatic acceptance stopped (PR 23), from the moment it stops. A count beside
// "Interfaces" in the menu for who may see the connections, and a banner for who can do something about it: have messages
// processed again, or start acceptance again. It wakes nobody: it shows in the application only. Dismissing the banner lasts
// until the page is loaded again, or until a connection has a newer problem.
import { useState } from 'react';
import { Link, useRouterState } from '@tanstack/react-router';
import { AlertTriangle, X } from 'lucide-react';
import { interfaceAlertQuery, type InterfaceProblem } from '../api/interfaceAlert';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { Button } from '../components/Button';
import { focusIfLost } from '../components/focusAfterDialog';
import { useReadOnPage } from './useReadOnPage';
import countStyles from './IncomingCount.module.css';
import styles from './InterfaceAlert.module.css';

const messagesPage = '/admin/interfaces/messages';
const connectionsPath = '/admin/interfaces/connections/';

export function InterfaceAlertCount() {
  const problems = useReadOnPage(interfaceAlertQuery)?.problems.length ?? 0;
  if (problems === 0) return null;
  return (
    <span className={`${countStyles.count} ${countStyles.overdue}`}>
      <AlertTriangle aria-hidden="true" />
      <span aria-hidden="true">{problems}</span>
      <span className="sr-only">
        {' '}
        {problems === 1 ? '1 connection needs attention' : `${problems} connections need attention`}
      </span>
    </span>
  );
}

export function InterfaceAlertBanner({ user }: { user: CurrentUser }) {
  if (!hasPermission(user, Permissions.interfaceRead)) return null;
  const canReplay = hasPermission(user, Permissions.interfaceReplay);
  const canStartAgain = hasPermission(user, Permissions.interfaceActivate);
  return canReplay || canStartAgain ? <Banner canReplay={canReplay} canStartAgain={canStartAgain} /> : null;
}

/** Something of the connection's messages or its sending is wrong, beside or without a stop of its acceptance. */
const hasTraffic = (p: InterfaceProblem) =>
  p.held > 0 ||
  p.failed > 0 ||
  p.notProcessed > 0 ||
  p.notSent > 0 ||
  p.sendLate > 0 ||
  !!p.sendProblem ||
  p.sendNeeds.length > 0;

/** What identifies the problems on show: another connection, or a newer problem of one, is news. */
const newsOf = (problems: InterfaceProblem[]) => problems.map((p) => [p.connectionId, p.latestUtc] as const);

/** The newest problem of each connection that was dismissed, for as long as the page is loaded. */
const dismissed = new Map<string, string>();

function Banner({ canReplay, canStartAgain }: { canReplay: boolean; canStartAgain: boolean }) {
  const alert = useReadOnPage(interfaceAlertQuery);
  const path = useRouterState({ select: (s) => s.location.pathname });
  const [, shownAgain] = useState(0);
  // Each reader is shown what they can do something about: a stop to who may start acceptance again, the rest to who may
  // have messages processed again. And what the page they are on does not say itself: a stop is on its connection's page,
  // the rest on the messages.
  const problems = (alert?.problems ?? [])
    .map((p) => ({
      ...p,
      stopped: !!p.acceptanceStopped && canStartAgain && !path.endsWith(`${connectionsPath}${p.connectionId}`),
      traffic: hasTraffic(p) && canReplay && !path.endsWith(messagesPage),
    }))
    .filter((p) => p.stopped || p.traffic)
    .filter((p) => (dismissed.get(p.connectionId) ?? '') < p.latestUtc);
  const only = problems.length === 1 ? problems[0] : undefined;
  // A stop alone is answered on the connection's own page, under "Incoming data"; anything else in the messages.
  const stopAlone = only && !only.traffic ? only : undefined;
  if (problems.length === 0) return null;
  return (
    <div className={styles.banner} role="status" data-testid="interface-alert">
      <AlertTriangle aria-hidden="true" className={styles.icon} />
      <p className={styles.text}>
        {only ? (
          <>
            <strong>{only.connectionName} needs attention.</strong>{' '}
            {[only.stopped ? stopText(only) : '', only.traffic ? problemText(only) : ''].filter(Boolean).join(' ')}
          </>
        ) : (
          <>
            <strong>{problems.length} interface connections need attention:</strong>{' '}
            {problems.map((p, i) => (
              <span key={p.connectionId}>
                {i > 0 && ', '}
                {p.stopped ? (
                  <Link to="/admin/interfaces/connections/$connectionId" params={{ connectionId: p.connectionId }}>
                    {p.connectionName}
                  </Link>
                ) : (
                  p.connectionName
                )}
              </span>
            ))}
            .
          </>
        )}{' '}
        {stopAlone ? (
          <Link to="/admin/interfaces/connections/$connectionId" params={{ connectionId: stopAlone.connectionId }}>
            Open the connection
          </Link>
        ) : (
          problems.some((p) => p.traffic) && (
            <Link to={messagesPage} search={only ? { connection: only.connectionId } : {}}>
              See the messages
            </Link>
          )
        )}
      </p>
      <Button
        variant="quiet"
        aria-label="Dismiss the interface alert"
        onPress={() => {
          for (const [id, latest] of newsOf(problems)) dismissed.set(id, latest);
          shownAgain((n) => n + 1);
          // The button goes with the banner.
          focusIfLost(() => document.getElementById('main-content'));
        }}
      >
        <X aria-hidden="true" />
      </Button>
    </div>
  );
}

/** Why acceptance stopped, in a few words. A word a later version stored says nothing here: the stop holds all the same. */
const stoppedBy: Record<string, string> = {
  TooMany: 'more arrived within an hour than it may accept',
  OftenOverruled: 'people undid or overruled too many of its latest changes',
  OurErrors: 'several tries to accept a change failed on our side',
  MappingChanged: 'a new version of its field matching was put live',
  AgreementDue: 'the review date of its agreement has passed',
};

/** "Automatic acceptance stopped: more arrived within an hour than it may accept. What it brings waits for a person." */
export function stopText({ acceptanceStopReason }: Pick<InterfaceProblem, 'acceptanceStopReason'>): string {
  const why = acceptanceStopReason ? stoppedBy[acceptanceStopReason] : undefined;
  return `Automatic acceptance stopped${why ? `: ${why}` : ''}. What it brings waits for a person in Incoming review.`;
}

const messages = (n: number) => `${n.toLocaleString('en-US')} ${n === 1 ? 'message' : 'messages'}`;

const records = (n: number) => `${n.toLocaleString('en-US')} ${n === 1 ? 'record' : 'records'}`;

/** What is wrong with a connection's other system (PR 12b), beside "it is not answering". */
const refusals: Partial<Record<NonNullable<InterfaceProblem['sendProblem']>, string>> = {
  CredentialRefused: 'It refuses our credential',
  SlowDown: 'It asked us to slow down',
};

/** "It is not answering, so nothing can be sent to it now. 12 messages are held and 1 failed. 2 records could not be sent." */
export function problemText({
  held,
  failed,
  notProcessed,
  sendProblem,
  notSent,
  sendLate,
  sendNeeds,
}: InterfaceProblem): string {
  const sentences: string[] = [];
  if (sendNeeds.length > 0) sentences.push(`Nothing can be sent now: ${sendNeeds.join('; ')}.`);
  else if (sendProblem)
    sentences.push(`${refusals[sendProblem] ?? 'It is not answering'}, so nothing can be sent to it now.`);
  const parts: string[] = [];
  if (held > 0) parts.push(`${messages(held)} ${held === 1 ? 'is' : 'are'} held`);
  if (failed > 0) parts.push(`${parts.length === 0 ? messages(failed) : failed.toLocaleString('en-US')} failed`);
  if (notProcessed > 0)
    parts.push(
      `${parts.length === 0 ? messages(notProcessed) : notProcessed.toLocaleString('en-US')} should have been worked through by now`,
    );
  const last = parts.pop();
  if (last) sentences.push(parts.length > 0 ? `${parts.join(', ')} and ${last}.` : `${last}.`);
  if (notSent > 0) sentences.push(`${records(notSent)} could not be sent.`);
  if (sendLate > 0) sentences.push(`${records(sendLate)} should have been sent by now.`);
  return sentences.join(' ');
}
