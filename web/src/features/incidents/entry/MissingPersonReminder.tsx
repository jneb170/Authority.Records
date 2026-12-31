// The Texas reminder on a missing person's page (roadmap 4.13, entry by type, "The four that are no crime"; ruled 27 December 2026): when
// the report was received, the time the law names after it, and the article by the person's age. A reminder and nothing more: no color of
// alarm, no count down, nothing saved, and never a word that says the entry was made or a duty met, which this product cannot know.
import { Dd } from '../../../components/Value';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { articleOf, type MissingPersonEntryLaw } from './noCrime';
import type { StagedPerson } from './startRequest';
import styles from '../incidents.module.css';
import own from './entry.module.css';

export interface MissingPersonReminderProps {
  /** The articles of the agency's state; a state with none on file has no reminder. */
  law: MissingPersonEntryLaw;
  /** Whoever is on the page as missing. */
  missing: readonly StagedPerson[];
  /** "Reported on" as the page holds it: a date and time on the agency's clock, and the instant it means, or null while it is no time. */
  receivedLocal: string;
  receivedIso: string | null;
  zone: string;
  clock: string;
}

export function MissingPersonReminder({
  law,
  missing,
  receivedLocal,
  receivedIso,
  zone,
  clock,
}: MissingPersonReminderProps) {
  const received = receivedIso === null ? undefined : utcInstant(receivedIso);
  const article = articleOf(law, missing, receivedLocal.slice(0, 10));
  const hours = law.withinHours;
  return (
    <section className={styles.card} aria-labelledby="entry-two-hours-title">
      <h2 id="entry-two-hours-title" className={styles.cardTitle}>
        {hours} hours from the report
      </h2>
      <div className={own.reminder}>
        {received === undefined ? (
          <p>Enter “Reported on”, below, to see the time {hours} hours after it.</p>
        ) : (
          <dl className={own.twoTimes}>
            <div>
              <dt>Report received</dt>
              <Dd>{formatInstant(received, zone, clock)}</Dd>
            </div>
            <div>
              <dt>{hours} hours later</dt>
              <Dd>{formatInstant(received + hours * 3_600_000, zone, clock)}</Dd>
            </div>
          </dl>
        )}
        <div>
          <p>
            {article === 'child' ? (
              <>
                For a person under {law.adultAge}, <strong>{law.childArticle}</strong> has
              </>
            ) : article === 'adult' ? (
              <>
                For a person {law.adultAge} or older, <strong>{law.adultArticle}</strong> has
              </>
            ) : (
              <>
                For a person under {law.adultAge}, <strong>{law.childArticle}</strong>; {law.adultAge} or older,{' '}
                <strong>{law.adultArticle}</strong>. The date of birth decides which. Both have
              </>
            )}{' '}
            the agency enter the name in the state and national files immediately, and no later than {hours} hours after
            it received the report, where the national file’s criteria are met.
          </p>
          <p>Also within {hours} hours:</p>
          <ul className={own.alsoDue}>
            {article !== 'adult' &&
              law.childAlso.map((line) => (
                <li key={line}>
                  {article === 'either' && <strong>Under {law.adultAge}: </strong>}
                  {line}
                </li>
              ))}
            {article !== 'child' &&
              law.adultAlso.map((line) => (
                <li key={line}>
                  {article === 'either' && <strong>{law.adultAge} or older: </strong>}
                  {line}
                </li>
              ))}
          </ul>
          <p className={own.quiet}>
            A reminder only. The entry is made in the state system, not on this page, and nothing here says whether it
            was made. If the report came in earlier, change “Reported on”.
          </p>
        </div>
      </div>
    </section>
  );
}
