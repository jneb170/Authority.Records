// The name's photos, display only: the primary one large, the others as thumbnails, each with its date and the file
// name the record holds. Adding, making primary and removing are in the classic view (linked from here). Shown only to
// who holds records.read (the gallery query and the image route need it); the caller checks.
import { useQuery } from '@tanstack/react-query';
import { ExternalLink } from 'lucide-react';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstantDate } from '../cases/caseTime';
import { nameMugshotsQuery, type Mugshot } from './api';
import styles from './names.module.css';

export function NameMugshots({
  nameId,
  title,
  classic,
  timeZoneId,
  canChange,
}: {
  nameId: string;
  title: string;
  classic: string;
  timeZoneId: string;
  /** The user may change photos (records.write and name.write) and the name is not merged away. */
  canChange: boolean;
}) {
  const { data, error, isPending } = useQuery(nameMugshotsQuery(nameId));
  const photos = data ?? [];
  const primary = photos.find((m) => m.isPrimary) ?? photos[0];
  const others = photos.filter((m) => m !== primary);
  const taken = (m: Mugshot) => formatInstantDate(m.capturedAtUtc, timeZoneId);
  const alt = (m: Mugshot) => `Mugshot of ${title}, taken ${taken(m)}${m.fileName ? ` (${m.fileName})` : ''}`;

  return (
    <section className={styles.card} aria-labelledby="name-photos">
      <h2 id="name-photos" className={styles.cardTitle}>
        Photos
      </h2>
      {isPending && <p className={styles.muted}>Loading photos…</p>}
      {error && <ProblemMessage error={error} action="Could not load the photos" />}
      {!isPending && !error && photos.length === 0 && <p className={styles.muted}>No photos on this record.</p>}
      {primary && (
        <figure className={styles.photoMain}>
          <img className={styles.photo} src={primary.publicUrl} alt={alt(primary)} />
          <figcaption className={styles.photoCaption}>
            {primary.isPrimary && 'Primary · '}
            {taken(primary)} · {primary.fileName}
          </figcaption>
        </figure>
      )}
      {others.length > 0 && (
        <ul className={styles.thumbs} aria-label="Other photos">
          {others.map((m) => (
            <li key={m.id}>
              <figure>
                <img src={m.publicUrl} alt={alt(m)} />
                <figcaption>
                  {taken(m)} · {m.fileName}
                </figcaption>
              </figure>
            </li>
          ))}
        </ul>
      )}
      <a href={classic}>
        <ExternalLink aria-hidden="true" />{' '}
        {canChange ? 'Add or change photos in the classic view' : 'Open in the classic view'}
      </a>
    </section>
  );
}
