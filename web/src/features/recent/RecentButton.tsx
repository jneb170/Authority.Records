// "Recent" in the top bar (roadmap 5.1): opens and shuts the panel. Not a menu's button: the panel stays open beside the page.
import { History } from 'lucide-react';
import { Button } from '../../components/Button';
import { recentButtonId, recentPanelId, useRecentPanel } from './RecentProvider';
import styles from './recent.module.css';

export function RecentButton() {
  const panel = useRecentPanel();
  if (!panel) return null;
  return (
    <Button
      id={recentButtonId}
      className={styles.button ?? ''}
      aria-label="Recent"
      aria-expanded={panel.isOpen}
      aria-controls={panel.isOpen ? recentPanelId : undefined}
      onPress={panel.isOpen ? panel.close : panel.open}
    >
      <History aria-hidden="true" />
      <span className={styles.buttonText}>Recent</span>
    </Button>
  );
}
