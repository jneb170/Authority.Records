// "Recently opened" for the home page (roadmap 5.1): the latest five, each a link to its record, and the way to the whole list.
// It stands by itself, after the pinned records: it reads its own data, and folds to one line with nothing opened yet. Beside
// the open Recent panel, which starts with the same records, it is not there and asks for nothing.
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
  const inPanel = panel?.isOpen === true && panel.place === 'column';
  const list = useQuery({ ...latestRecentQuery(shown), enabled: !inPanel });
  const { data: settings } = useAgencySettings();
  if (inPanel || !settings || (!list.data && !list.error)) return null;
  const zone = { timeZone: settings.timeZoneId, clock: settings.timeDisplayFormat };
  const items = list.data?.items ?? [];
  const folded = list.data !== undefined && items.length === 0;
  return (
    <section className={folded ? home.sectionFolded : home.section} aria-labelledby="home-recent-title">
      <div className={styles.homeHead}>
        <div className={home.sectionHeader}>
          <span className={home.kicker}>Recent</span>
          <h2 id="home-recent-title" className={home.sectionTitle}>
            Recently opened
          </h2>
        </div>
        {panel && items.length > 0 && (
          <Button variant="quiet" onPress={panel.open}>
            See all
          </Button>
        )}
      </div>
      {list.error && <ProblemMessage error={list.error} action="Could not load your recent records" />}
      {folded && <p className={home.muted}>Nothing here yet. A record shows up as soon as you open it.</p>}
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
