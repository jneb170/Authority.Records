// What of a boundary file was left out, by the feature or the line, for whoever loaded it to put right.
import { useState } from 'react';
import { Button } from '../../components/Button';
import type { AreaFileProblem } from './api';
import styles from './geofile.module.css';

const first = 8;

export function FileProblems({
  problems,
  total,
  format,
}: {
  problems: readonly AreaFileProblem[];
  /** How many there were: the server lists the first 200. */
  total: number;
  format: string;
}) {
  const [showsAll, setShowsAll] = useState(false);
  const listed = showsAll ? problems : problems.slice(0, first);
  const place = format === 'AddressRanges' ? 'Line' : 'Feature';
  return (
    <>
      <ul className={styles.problems} aria-label="What was left out">
        {listed.map((p) => (
          <li key={p.number}>
            <strong>
              {place} {p.number}:
            </strong>{' '}
            {p.message}
          </li>
        ))}
      </ul>
      {problems.length > listed.length ? (
        <Button variant="quiet" onPress={() => setShowsAll(true)}>
          Show all {problems.length.toLocaleString('en-US')}
        </Button>
      ) : (
        total > problems.length && (
          <p className={styles.note}>
            These are the first {problems.length.toLocaleString('en-US')} of {total.toLocaleString('en-US')}.
          </p>
        )
      )}
    </>
  );
}
