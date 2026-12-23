// Says that a list shows only what the person's starting filter lets through (roadmap 3.11 PR 9b), and offers the rest in one step:
// a report that is there must never look missing because of a choice made weeks ago. What was typed is kept, so a number
// that was not found is searched for again in everything.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { mySettingsQuery } from '../api/mySettings';
import { showsStart, startingFilter } from './listSettings';
import { recordList, type RecordListId } from './recordLists';
import styles from './lists.module.css';

export function StartingFilterNote({ list: id, params }: { list: RecordListId; params: object }) {
  const { data: mine } = useQuery(mySettingsQuery);
  const list = recordList(id);
  const start = startingFilter(mine, id);
  const everything = list.filters?.[0]?.label;
  if (!start || !everything || list.widens || !showsStart(start, params)) return null;
  const without = (prev: Record<string, unknown>) => ({
    ...prev,
    ...Object.fromEntries(Object.keys(start.search).map((key) => [key, undefined])),
    // On the deleted list too, "every current report" is the current ones.
    deleted: undefined,
    page: undefined,
    everything: true,
  });
  return (
    <p className={styles.note} data-testid="starting-filter">
      Showing your starting filter: {start.label}.{' '}
      <Link className="standaloneLink" to={list.to as never} search={without as never} state={true}>
        Show {everything.charAt(0).toLowerCase() + everything.slice(1)}
      </Link>{' '}
      <Link className="standaloneLink" to="/settings">
        Change it in My settings
      </Link>
    </p>
  );
}
