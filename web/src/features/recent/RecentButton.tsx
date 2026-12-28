// What opens the Recent panel (roadmap 5.1), always where the panel comes from, the right edge. At a desk: a tab down the whole
// edge, which the panel takes the place of. On a phone, which has no room for one: a button at the header's end, as the menu's is
// at its start. And a skip link, since the panel comes after the whole page for the keyboard.
import { History } from 'lucide-react';
import { Button as AriaButton } from 'react-aria-components';
import { Button } from '../../components/Button';
import { frameStyles } from '../../layout/AppFrame';
import { recentButtonId, recentPanelId, useRecentPanel } from './RecentProvider';
import styles from './recent.module.css';

/** The header's button, on a phone or an upright tablet. */
export function RecentButton() {
  const panel = useRecentPanel();
  if (panel?.place !== 'sheet') return null;
  return (
    <Button
      id={recentButtonId}
      variant="quiet"
      className={styles.button ?? ''}
      aria-label="Recent"
      aria-haspopup="dialog"
      aria-expanded={panel.isOpen}
      onPress={panel.open}
    >
      <History aria-hidden="true" />
    </Button>
  );
}

/** The tab down the right edge. Under a panel that lies over the page it keeps its room, so that the page does not move. */
export function RecentTab() {
  const panel = useRecentPanel();
  if (!panel || panel.place === 'sheet' || (panel.isOpen && panel.place === 'column')) return null;
  return (
    <div className={styles.tabRoom} data-covered={panel.isOpen || undefined}>
      <AriaButton
        id={recentButtonId}
        className={styles.tab ?? ''}
        aria-label="Recent"
        aria-expanded={panel.isOpen}
        onPress={panel.open}
      >
        <History aria-hidden="true" />
        <span className={styles.tabText}>Recent</span>
      </AriaButton>
    </div>
  );
}

export function RecentSkipLink() {
  const panel = useRecentPanel();
  if (!panel || panel.place === 'sheet') return null;
  return (
    <a
      className={frameStyles.skipLink}
      href={`#${recentPanelId}`}
      onClick={(event) => {
        event.preventDefault();
        // One that opens takes the focus by itself.
        if (panel.isOpen) document.getElementById(recentPanelId)?.focus();
        else panel.open();
      }}
    >
      Skip to Recent
    </a>
  );
}
