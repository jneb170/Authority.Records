// The reader's own two lists at the top of home (roadmap 4.4): what others did to their work, and the to-dos they typed for
// themselves. Side by side while the page has room, one under the other when it does not; an empty one is a line.
import { Notifications } from './Notifications';
import { ToDos } from './ToDos';
import styles from './homeLists.module.css';

/** For a reader of records: both requests ask records.read. */
export function HomeLists() {
  return (
    <div className={styles.lists}>
      <Notifications />
      <ToDos />
    </div>
  );
}
