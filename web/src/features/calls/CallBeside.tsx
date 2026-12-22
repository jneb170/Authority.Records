// The call beside a report being started from it (roadmap 1G.0 PR 8, D12): the server copies the number and the time, and
// the rest is dispatch's to read and the officer's to write. Its address is looked for among the agency's locations; the
// officer chooses one, and dispatch's text is never stored as a place (D14).
import { useId } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ExternalLink, MapPin } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { locationSearchQuery } from '../../api/lookups';
import { Button } from '../../components/Button';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { locationLine, locationSub } from '../../components/LocationPicker';
import type { Call } from './api';
import { CallFacts, CallTimes } from './CallParts';
import styles from './calls.module.css';

/** At most this many places are offered: with more, the address says too little and the picker's search is the way. */
const offered = 3;

export function CallBeside({
  call,
  settings,
  canSearchPlaces,
  chosenPlace,
  onUsePlace,
}: {
  call: Call;
  settings: AgencySettings;
  canSearchPlaces: boolean;
  chosenPlace: string | null;
  onUsePlace: (locationId: string) => void;
}) {
  const address = call.address?.trim() ?? '';
  const places = useQuery({ ...locationSearchQuery(address), enabled: canSearchPlaces && address.length >= 2 });
  const matches = places.data?.items ?? [];
  const id = useId();
  const use = (locationId: string) => {
    onUsePlace(locationId);
    // The button gives way to the word that says it is done.
    focusWhenPresent(() => document.getElementById(`${id}-${locationId}`));
  };
  return (
    <aside className={styles.card} aria-labelledby="call-beside">
      <h2 id="call-beside" className={styles.cardTitle}>
        Call <span className={styles.mono}>{call.callNumber}</span>
      </h2>
      <p className={styles.note}>
        From dispatch, to write from. The call number and the time received are filled in for you; nothing else is
        copied.
      </p>
      <CallFacts call={call} />
      <h3 className={styles.subTitle}>Times</h3>
      <CallTimes call={call} settings={settings} />
      {matches.length > 0 && matches.length <= offered && (
        <>
          <h3 className={styles.subTitle}>Your locations at that address</h3>
          <ul className={styles.places}>
            {matches.map((l) => (
              <li key={l.id}>
                <span>
                  {locationLine(l)}
                  <span className={styles.muted}>
                    {[locationSub(l), l.commonPlaceName, `ID ${l.recordNumber}`].filter(Boolean).join(', ')}
                  </span>
                </span>
                {l.id === chosenPlace ? (
                  <span id={`${id}-${l.id}`} tabIndex={-1} className={styles.muted}>
                    In the report
                  </span>
                ) : (
                  <Button onPress={() => use(l.id)} aria-label={`Use this place: ${locationLine(l)}`}>
                    <MapPin aria-hidden="true" />
                    Use this place
                  </Button>
                )}
              </li>
            ))}
          </ul>
        </>
      )}
      {(call.hasCaller || call.hasRemarks) && (
        <p>
          <a className="standaloneLink" href={`/app/calls/${call.id}`} target="_blank" rel="noopener noreferrer">
            Caller and remarks are on the call’s page
            <ExternalLink aria-hidden="true" className={styles.inlineIcon} />
            <span className="sr-only"> (opens in a new tab)</span>
          </a>
        </p>
      )}
    </aside>
  );
}
