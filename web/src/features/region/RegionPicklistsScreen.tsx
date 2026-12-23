// The picklists a region may publish to its agencies (roadmap 3.11, PR 12, D31), in their groups, each saying whether it
// is published, locked, and in every agency. Each opens its list (RegionPicklistScreen). For a jurisdiction administrator,
// as the region's settings are; the route answers "Page not found" to anyone else.
import { useDeferredValue, useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Lock } from 'lucide-react';
import { TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { regionPicklistsQuery, type RegionPicklistSummary } from './api';
import { byPicklistGroup, listState, matchesPicklist } from './regionPicklists';
import styles from './region.module.css';

export function RegionPicklistsScreen() {
  const { data, error } = useQuery(regionPicklistsQuery);
  const [find, setFind] = useState('');
  const term = useDeferredValue(find);

  useEffect(() => {
    document.title = 'Region picklists — Authority Records';
  }, []);

  const shown = (data ?? []).filter((l) => matchesPicklist(l, term));
  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Region picklists"
        meta="Lists every agency of your region can share, such as jails, courts and prosecutors"
      />
      <p className={styles.note}>
        Publishing a list copies its items into each agency&rsquo;s own list. What an agency changed stays its own,
        unless you lock the list: then every agency uses exactly the region&rsquo;s. You see what changes in each agency
        before anything is saved. The official NCIC and NIBRS code tables are not here: no region chooses their codes.
      </p>
      {!data ? (
        error ? (
          <ProblemMessage error={error} action="Could not load the region's picklists" />
        ) : (
          <p role="status">Loading the region&rsquo;s picklists…</p>
        )
      ) : (
        <>
          <div className={styles.find}>
            <TextField
              label="Find a picklist"
              type="search"
              placeholder="Its name or what it is for"
              value={find}
              onChange={setFind}
              enterKeyHint="search"
              spellCheck={false}
            />
          </div>
          <p className={styles.note} role="status">
            {term
              ? `${shown.length} of ${data.length} lists match.`
              : `${data.filter((l) => l.published).length} of ${data.length} lists published.`}
          </p>
          {byPicklistGroup(shown).map((g) => (
            <section key={g.key} className={styles.area} aria-label={g.name}>
              <h2>{g.name}</h2>
              <ul className={`${styles.cards} ${styles.lists}`}>
                {g.lists.map((l) => (
                  <ListCard key={l.type} list={l} />
                ))}
              </ul>
            </section>
          ))}
        </>
      )}
    </>
  );
}

function ListCard({ list }: { list: RegionPicklistSummary }) {
  return (
    <li className={styles.card}>
      <Link to="/region/picklists/$type" params={{ type: list.type }} className={`${styles.cardLink} standaloneLink`}>
        {list.name}
      </Link>
      <p className={styles.text}>{list.description}</p>
      <div className={styles.tags}>
        {list.published && <span className={styles.tag}>Published</span>}
        {list.locked && (
          <span className={styles.lock}>
            <Lock aria-hidden="true" />
            Locked
          </span>
        )}
        <span className={styles.muted}>{listState(list)}</span>
      </div>
    </li>
  );
}
