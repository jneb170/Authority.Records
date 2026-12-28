// Two questions about the agency the session works in, mounted once in the signed-in shell (AppShell.tsx):
//  - `AgencyChangedNotice` (classic B0, D17): the session moved to another agency while this tab was editing. The work
//    stays on screen, nothing of it can be saved (the server refuses a request stating the page's agency, 409
//    `agency-changed`), and the user chooses: switch back and carry on, or discard and continue where the session is.
//    Blocking: it closes only on a choice, or when the session is back in the page's agency.
//  - `AgencyLinkPrompt` (D21): a link that says which agency it is for (`?agency=<id>`). When that is another of the
//    user's agencies, the shell asks before switching, and switches only on a click; any other value is ignored
//    without a word. The parameter is taken out of the address either way, and no GET ever changes the agency.
import { useEffect, useId, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useRouter, useRouterState } from '@tanstack/react-router';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from './actionSlot';
import { api, unwrap } from '../api/client';
import { ApiProblem, ProblemCodes } from '../api/problems';
import {
  agenciesOf,
  discardAndContinue,
  followAgencyRestored,
  switchAgency,
  useHoldsShownOnce,
  switchBack,
  tabEditing,
  useAgencyNotice,
  type AgencyNotice,
} from '../auth/activeAgency';
import { safeReturnPath } from '../auth/returnPath';
import type { CurrentUser } from '../auth/session';
import { Button } from '../components/Button';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { ProblemMessage } from '../components/ProblemMessage';
import { StatusMessage } from '../components/StatusMessage';
import dialogStyles from '../components/dialog.module.css';
import styles from './AgencyChangedNotice.module.css';
import { SwitchProblem } from './AgencySwitcher';

/** The name of one of the user's agencies, or a neutral phrase when the list does not hold it. */
function agencyName(user: CurrentUser, id: string | null | undefined): string | undefined {
  return id ? agenciesOf(user).find((a) => a.id === id)?.name : undefined;
}

/** `user` is the session as this page loaded it: its agency is the page's. */
export function AgencyChangedNotice({ user }: { user: CurrentUser }) {
  const notice = useAgencyNotice();
  // Mounted only while shown, so each notice starts with nothing pending and no refusal from the last.
  return notice ? <NoticeDialog notice={notice} user={user} /> : null;
}

function NoticeDialog({ notice, user }: { notice: AgencyNotice; user: CurrentUser }) {
  const queryClient = useQueryClient();
  // Where the session is now, asked again for each piece of news. Asked directly: the page's own session query keeps
  // what the page loaded with.
  const where = useQuery({
    queryKey: ['agency-notice', notice.seq],
    queryFn: () => unwrap(() => api.GET('/api/v1/auth/me')),
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const holds = useHoldsShownOnce();
  const bodyId = useId();

  // The session is back in this page's agency (switched back in the classic view, say): nothing is left to ask.
  const back = where.data !== undefined && where.data.agencyId === user.agencyId;
  useEffect(() => {
    if (back) followAgencyRestored(queryClient);
  }, [back, queryClient]);

  const here = user.agencyName ?? agencyName(user, user.agencyId) ?? 'the agency this page was opened in';
  const now =
    where.data?.agencyName ?? agencyName(user, where.data?.agencyId ?? notice.sessionAgencyId) ?? 'another agency';
  // The page's agency is not one the account may work in any more: switching back would be refused.
  const gone = problem instanceof ApiProblem && problem.code === ProblemCodes.notFound;
  // "Switch back", which had the focus, goes once it is refused for good: the one choice left takes it.
  const discard = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (gone) discard.current?.focus();
  }, [gone]);

  const onSwitchBack = async () => {
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await switchBack(queryClient);
    } catch (error) {
      setProblem(error);
    } finally {
      setBusy(false);
    }
  };

  return (
    <ModalOverlay isOpen={!back} isDismissable={false} isKeyboardDismissDisabled className={dialogStyles.overlay}>
      <Modal className={dialogStyles.modal}>
        <Dialog role="alertdialog" aria-describedby={bodyId} className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            Your session is now working in {now}
          </Heading>
          <div className={dialogStyles.body}>
            <p id={bodyId}>
              This page was opened in {here}, and what you are editing here belongs to it. Nothing here can be saved
              until the session is back in {here}.
            </p>
            {holds && !gone && (
              <p>It also shows something only once, which discarding loses. To keep it, switch back to {here} first.</p>
            )}
            {holds && gone && <p>It also shows something only once, which discarding loses.</p>}
            {gone ? (
              <StatusMessage kind="error" title={`You cannot work in ${here} now`}>
                The session cannot go back to it, so what is typed here cannot be saved. Your administrator decides
                which agencies you work in.
              </StatusMessage>
            ) : (
              problem !== undefined && <ProblemMessage error={problem} action={`Could not switch back to ${here}`} />
            )}
          </div>
          <div className={`${dialogStyles.actions} ${styles.actions}`}>
            {!gone && (
              // The choice that loses nothing takes focus (WAI-ARIA APG: the least destructive action).
              // eslint-disable-next-line jsx-a11y/no-autofocus
              <Button autoFocus variant="primary" isPending={busy} onPress={() => void onSwitchBack()}>
                Switch back to {here}
              </Button>
            )}
            <Button
              ref={discard}
              variant={gone ? 'primary' : 'secondary'}
              isDisabled={busy}
              onPress={() => discardAndContinue(queryClient)}
            >
              Discard and continue in {now}
            </Button>
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

/** The address without `agency`, for the load after a switch the link asked for. */
function withoutAgencyParameter(href: string): string {
  const url = new URL(href, window.location.origin);
  url.searchParams.delete('agency');
  return url.pathname + url.search + url.hash;
}

export function AgencyLinkPrompt({ user }: { user: CurrentUser }) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const raw: unknown = useRouterState({
    select: (s) => (s.location.search as Record<string, unknown>).agency as unknown,
  });
  const [seen, setSeen] = useState<unknown>();
  const [link, setLink] = useState<{ id: string; name: string; href: string }>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();

  // Read once per value: only one of the user's agencies other than the one the session works in, and never over
  // work in progress. Anything else is ignored without a word.
  if (raw !== seen) {
    setSeen(raw);
    const id = typeof raw === 'string' ? raw.toLowerCase() : undefined;
    const agency = id ? agenciesOf(user).find((a) => a.id.toLowerCase() === id) : undefined;
    if (agency && agency.id !== user.agencyId && !tabEditing()) {
      const href = safeReturnPath(withoutAgencyParameter(router.history.location.href));
      setLink({ id: agency.id, name: agency.name, href });
    }
  }

  // Out of the address, so a reload or a copied address does not ask again.
  useEffect(() => {
    if (raw === undefined) return;
    const { location } = router.history;
    router.history.replace(safeReturnPath(withoutAgencyParameter(location.href)), location.state, {
      ignoreBlocker: true,
    });
  }, [raw, router]);

  const confirm = async () => {
    if (!link || busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await switchAgency(queryClient, link.id, link.href);
    } catch (error) {
      setProblem(error);
      setBusy(false);
    }
  };

  return (
    <ConfirmDialog
      isOpen={link !== undefined}
      title={`Switch to ${link?.name ?? 'another agency'}?`}
      // Short: the question names both agencies, and the buttons share one row.
      confirmLabel={busy ? 'Switching…' : 'Switch agency'}
      cancelLabel="Stay here"
      onCancel={() => {
        if (!busy) setLink(undefined);
      }}
      onConfirm={() => void confirm()}
    >
      <p>
        This link is for {link?.name}. You are working in {user.agencyName ?? 'another agency'}. Switch to {link?.name}{' '}
        and open the link?
      </p>
      {problem !== undefined && <SwitchProblem error={problem} name={link?.name} />}
    </ConfirmDialog>
  );
}
