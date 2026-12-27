// "Recently opened" for the home page (roadmap 5.1): the latest five, each a link to its record, and the way to the whole list.
// It stands by itself: it reads its own data and shows nothing for a user who has no such list.
import { useQuery } from '@tanstack/react-query';
import { useAgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import home from '../home/home.module.css';
import { latestRecentQuery } from './api';
import { recentWhen } from './recentList';
import { useRecentPanel } from './RecentProvider';
import { RecentRow } from './RecentRow';
import styles from './recent.module.css';

const shown = 5;

export function RecentlyOpened() {
  const panel = useRecentPanel();
  const list = useQuery(latestRecentQuery(shown));
  const { data: settings } = useAgencySettings();
  if (!settings || (!list.data && !list.error)) return null;
  const zone = { timeZone: settings.timeZoneId, clock: settings.timeDisplayFormat };
  const items = list.data?.items ?? [];
  return (
    <section className={home.section} aria-labelledby="home-recent-title">
      <div className={styles.homeHead}>
        <h2 id="home-recent-title" className={home.sectionTitle}>
          Recently opened
        </h2>
        {panel && items.length > 0 && (
          <Button variant="quiet" onPress={panel.open}>
            See all
          </Button>
        )}
      </div>
      {list.error && <ProblemMessage error={list.error} action="Could not load your recent records" />}
      {list.data && items.length === 0 && (
        <p className={home.muted}>Nothing here yet. A record shows up as soon as you open it.</p>
      )}
      {items.length > 0 && (
        <ul className={`${styles.rows} ${styles.homeRows}`}>
          {items.map((item) => (
            <li key={`${item.recordType}:${item.recordId}`}>
              <RecentRow item={item} when={recentWhen(item, zone)} />
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
