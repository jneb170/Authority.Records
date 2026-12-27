// Under the location's heading, on one line: the agency's areas it is in today (roadmap 1.12, D18) and whether somebody has checked it
// (D8), with Verify. The areas are the reader's own agency's: another agency that shares the location has its own.
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { BadgeCheck } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { areaFacts } from '../../api/areaText';
import { Button } from '../../components/Button';
import { focusIfLost } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { locationAreasQuery, refreshLocations, unlessDeleted, verifyLocation, type Location } from './api';
import styles from './locations.module.css';
import { Dd } from '../../components/Value';

export const isVerified = (location: Pick<Location, 'verificationStatus'>) =>
  location.verificationStatus === 'Verified';

/** Beside an address: a person has checked that it is right as recorded. */
export function VerifiedMark() {
  return (
    <span className={styles.verified}>
      <BadgeCheck aria-hidden="true" />
      Verified
    </span>
  );
}

export function PlaceFacts({
  location,
  settings,
  userId,
  canVerify,
  isVerifying,
  onVerifying,
}: {
  location: Location;
  settings: AgencySettings;
  userId: string;
  /** location.write, nobody else holding the record, and no edit of it under way. */
  canVerify: boolean;
  /** Under way, which the page knows: Verify lets the record's lock go at its end, so no edit may start meanwhile. */
  isVerifying: boolean;
  onVerifying: (isVerifying: boolean) => void;
}) {
  const queryClient = useQueryClient();
  const { data: areas, error: areasError } = useQuery({
    ...locationAreasQuery(location.id),
    enabled: unlessDeleted(location.id),
  });
  const section = useRef<HTMLElement>(null);
  const [error, setError] = useState<unknown>();
  const [said, setSaid] = useState('');
  const verified = isVerified(location);

  const verify = async () => {
    if (isVerifying) return;
    onVerifying(true);
    setError(undefined);
    setSaid('');
    try {
      // Its answer is not shown: it was read back under the lock that has since been let go, and would say "Locked by you".
      await verifyLocation(location, userId);
      setSaid('Location verified.');
    } catch (e) {
      setError(e);
    } finally {
      // After a refusal too: the record that was changed meanwhile, or is held now, is shown as it is.
      await refreshLocations(queryClient);
      onVerifying(false);
      // The button was off meanwhile, which can lose the focus. Not where another location is on screen by now.
      focusIfLost(
        () => section.current && (section.current.querySelector('button') ?? document.querySelector<HTMLElement>('h1')),
      );
    }
  };

  return (
    <section ref={section} className={styles.placeFacts} aria-label="Areas and verification">
      <dl>
        {areaFacts(areas ?? []).map((a) => (
          <div key={a.key}>
            <dt>{a.label}</dt>
            <Dd className={a.isKnown ? styles.areaKnown : styles.muted}>{a.text}</Dd>
          </div>
        ))}
        <div>
          <dt>Checked</dt>
          <Dd className={verified ? undefined : styles.muted}>
            {verified ? (
              <>
                <VerifiedMark />
                {location.verifiedAtUtc &&
                  ` ${formatInstant(utcInstant(location.verifiedAtUtc), settings.timeZoneId, settings.timeDisplayFormat)}`}
              </>
            ) : (
              'Not verified'
            )}
          </Dd>
        </div>
      </dl>
      {canVerify && (
        <Button variant={verified ? 'quiet' : 'secondary'} isDisabled={isVerifying} onPress={() => void verify()}>
          <BadgeCheck aria-hidden="true" />
          {verified ? 'Verify again' : 'Verify'}
        </Button>
      )}
      <p role="status" className="sr-only">
        {said}
      </p>
      {areasError && <ProblemMessage error={areasError} action="Could not load the location's areas" />}
      {error !== undefined && (
        <ProblemMessage error={error} action="Could not verify the location" onDismiss={() => setError(undefined)} />
      )}
    </section>
  );
}
