// The Picklists screen (classic retirement B5, in place of the classic Picklist Types page): every picklist the record,
// name, location and index pages offer, in its group, found by name, type key, description or group. Each opens its list
// (PicklistItemsScreen). For holders of admin.picklists; the route answers "Page not found" to anyone else. The types
// and their names come from the server (GET /api/v1/admin/picklists), never from this screen.
import { useDeferredValue, useEffect, useMemo, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { picklistListsQuery, type PicklistList } from './api';
import { groupLists, matchesList } from './picklistLists';
import styles from './picklists.module.css';

export function PicklistListsScreen() {
  const { data, error } = useQuery(picklistListsQuery);
  const [find, setFind] = useState('');
  const box = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const term = useDeferredValue(find);

  useEffect(() => {
    document.title = 'Picklists — Authority Records';
  }, []);

  const groups = useMemo(() => groupLists((data ?? []).filter((l) => matchesList(l, term))), [data, term]);
  const shown = groups.reduce((n, g) => n + g.lists.length, 0);

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Picklists"
        meta="The values offered in the lists of the record, name, location and index pages"
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load the picklists" />
      ) : !data ? (
        <p role="status">Loading the picklists…</p>
      ) : (
        <>
          <div className={styles.filter}>
            <TextField
              label="Find a picklist"
              type="search"
              help="By its name, its type key, what it is for or its group, such as name, location or court."
              inputRef={box}
              value={find}
              onChange={setFind}
              enterKeyHint="search"
              spellCheck={false}
            />
            {/* Clear takes itself away, so it puts the focus back in the box. */}
            {find && (
              <Button
                onPress={() => {
                  setFind('');
                  box.current?.focus();
                }}
              >
                Clear
              </Button>
            )}
          </div>
          <p className={styles.count} role="status">
            {term
              ? `${shown.toLocaleString('en-US')} of ${data.length.toLocaleString('en-US')} picklists match.`
              : `${data.length.toLocaleString('en-US')} picklists in ${groups.length} groups.`}
          </p>
          {groups.length === 0 ? (
            <p className={styles.note}>
              No picklists match that search. Try a broader term, or clear it to see them all.
            </p>
          ) : (
            groups.map((g) => <Group key={g.key} name={g.name} description={g.description} lists={g.lists} />)
          )}
        </>
      )}
    </>
  );
}

function Group({ name, description, lists }: { name: string; description: string; lists: PicklistList[] }) {
  return (
    <section className={styles.group} aria-labelledby={`group-${lists[0]?.groupKey}`}>
      <h2 id={`group-${lists[0]?.groupKey}`} className={styles.groupName}>
        {name}
      </h2>
      <p className={styles.note}>{description}</p>
      <ul className={styles.cards}>
        {lists.map((l) => (
          <li key={l.type} className={styles.card}>
            <Link to="/admin/picklists/$type" params={{ type: l.type }} className={`${styles.cardLink} standaloneLink`}>
              {l.displayName}
            </Link>
            <p className={styles.cardText}>{l.description}</p>
            <p className={styles.cardMeta}>
              <code>{l.type}</code>
              <span>{l.groupTag}</span>
              {l.ncicTable && <span>NCIC {l.ncicTable.field}</span>}
              {l.fromRegion && <span>{l.regionLocked ? 'Locked by the region' : 'From the region'}</span>}
            </p>
          </li>
        ))}
      </ul>
    </section>
  );
}
