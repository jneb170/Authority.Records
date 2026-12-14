// The "what's new" panel (roadmap 2.9): opens once per user after the release notes' newest version changes, and
// never again for that version (closing it remembers the version in this browser; nothing is stored on the server).
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from './actionSlot';
import { Button } from '../components/Button';
import { lastSeenVersion, markSeen, releaseNotesQuery } from './releaseNotes';
import styles from './WhatsNewPanel.module.css';

export function WhatsNewPanel({ userId }: { userId: string }) {
  const { data } = useQuery(releaseNotesQuery);
  const releases = data?.releases ?? [];
  const latest = releases[0]?.version;
  // Closing marks the version seen; until then the panel is open exactly when this user has not seen the newest one.
  const [closed, setClosed] = useState(false);
  // Versions are dates (2026-12-06) and compare as text, so a rollback to an older release does not reopen the panel.
  const seen = lastSeenVersion(userId);
  // A browser that has never opened the app has no version to compare with: it is not "after a change", so it records
  // the newest version and the panel waits for the next one (this also keeps it off every new test or demo visitor).
  useEffect(() => {
    if (latest && seen === null) markSeen(userId, latest);
  }, [latest, seen, userId]);
  const isOpen = !!latest && !closed && seen !== null && seen < latest;

  const close = () => {
    if (latest) markSeen(userId, latest);
    setClosed(true);
  };

  return (
    <ModalOverlay isOpen={isOpen} onOpenChange={(open) => !open && close()} isDismissable className={styles.overlay}>
      <Modal className={styles.modal}>
        <Dialog className={styles.dialog} data-testid="whats-new">
          <Heading slot="title" className={styles.title}>
            What&apos;s new
          </Heading>
          <div className={styles.body}>
            {releases.map((release) => (
              <section key={release.version} className={styles.release} aria-label={release.title}>
                <h3 className={styles.releaseTitle}>{release.title}</h3>
                <p className={styles.date}>{release.date}</p>
                <ul>
                  {release.items.map((item) => (
                    <li key={item}>{item}</li>
                  ))}
                </ul>
              </section>
            ))}
          </div>
          <div className={styles.actions}>
            {/* Initial focus inside a modal dialog is the dialog pattern (WAI-ARIA APG), not a page-load jump. */}
            {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
            <Button variant="primary" autoFocus onPress={close}>
              Close
            </Button>
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}
