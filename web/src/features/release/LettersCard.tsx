// The letters written to a request's requester (Documents/specs/3.4-letters-and-fees.md), on the request's page: each
// with where it stands, and "Write a letter" with the kinds the agency's state offers. A final letter that nobody has
// marked sent says so: nothing claims that it left the agency. The list holds nothing the clerk typed.
import { useState } from 'react';
import { Link } from '@tanstack/react-router';
import { MailPlus } from 'lucide-react';
import { Button } from '../../components/Button';
import { SelectField } from '../../components/fields';
import { formatWallDate } from '../../time/wallClock';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { ReleaseRequest } from './api';
import { LetterStatusBadge } from './ReleaseBadges';
import styles from './release.module.css';

export function LettersCard({
  request,
  timeZone,
  clock,
  canWrite,
  starting,
  onStart,
}: {
  request: ReleaseRequest;
  timeZone: string;
  clock: string;
  /** release.write on an open request: a closed one takes no new letter. */
  canWrite: boolean;
  starting: boolean;
  onStart: (kind: string) => void;
}) {
  const letters = request.letters ?? [];
  const kinds = request.letterKinds ?? [];
  const [kind, setKind] = useState<string>();
  return (
    <section className={styles.card} aria-labelledby="release-letters">
      <h2 id="release-letters" className={styles.cardTitle}>
        Letters to the requester
      </h2>
      {letters.length === 0 ? (
        <p className={styles.note}>No letter written here yet.</p>
      ) : (
        <ul className={styles.list} aria-label="Letters">
          {letters.map((l) => (
            <li key={l.id} className={styles.copyRow}>
              <span>
                <Link to="/release/$requestId/letters/$letterId" params={{ requestId: request.id, letterId: l.id }}>
                  Letter {l.sequence}: {l.kindLabel}
                </Link>{' '}
                <span className={styles.muted}>
                  {l.sentOn
                    ? `sent ${formatWallDate(l.sentOn)}`
                    : l.finalAtUtc
                      ? `made final ${formatInstant(utcInstant(l.finalAtUtc), timeZone, clock)}`
                      : `started ${formatInstant(utcInstant(l.createdAtUtc), timeZone, clock)}`}
                </span>
              </span>
              <LetterStatusBadge status={l.status} />
            </li>
          ))}
        </ul>
      )}
      {canWrite && kinds.length > 0 && (
        <div className={styles.letterStart}>
          <SelectField
            label="Write a letter"
            options={kinds.map((k) => ({ id: k.kind, label: k.citation ? `${k.label} (${k.citation})` : k.label }))}
            selectedKey={kind ?? null}
            onSelectionChange={setKind}
            placeholder="Choose the letter…"
          />
          <Button isDisabled={!kind} isPending={starting} onPress={() => kind && onStart(kind)}>
            <MailPlus aria-hidden="true" />
            Start the draft
          </Button>
        </div>
      )}
      <p className={styles.note}>
        A step recorded by hand works as before, for a letter written elsewhere. The request&apos;s dates move when a
        letter is marked sent, not when it is written.
      </p>
    </section>
  );
}
