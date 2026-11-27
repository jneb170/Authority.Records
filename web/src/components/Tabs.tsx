// Tabs over one panel: a labelled tab list whose selection the screen owns (a list's tab is usually in the URL), with
// manual activation, so the arrow keys move between tabs and Enter or Space opens one. Automatic activation would
// fetch a list, and add a history entry, for every tab the arrow passes over. The panel holds whatever the selected
// tab shows; each tab names itself, and any count it carries, in its accessible name.
import type { Key, ReactNode } from 'react';
import { Tab, TabList, TabPanel, Tabs as AriaTabs } from 'react-aria-components';
import styles from './Tabs.module.css';

export interface TabItem {
  key: string;
  label: string;
  /** A count shown beside the label, and read with it ("Overdue, 3"). */
  count?: number | undefined;
  /** Words that say why the count matters now ("2 overdue"): shown and read, so colour is never the only signal. */
  alert?: string | undefined;
}

export interface TabsProps {
  /** The tab list's label, for screen readers ("Case queues"). */
  label: string;
  tabs: TabItem[];
  selectedKey: string;
  onSelect: (key: string) => void;
  children: ReactNode;
}

export function Tabs({ label, tabs, selectedKey, onSelect, children }: TabsProps) {
  return (
    <AriaTabs
      className={styles.tabs}
      selectedKey={selectedKey}
      onSelectionChange={(key: Key) => onSelect(String(key))}
      keyboardActivation="manual"
    >
      <TabList aria-label={label} className={styles.list}>
        {tabs.map((t) => (
          <Tab
            key={t.key}
            id={t.key}
            className={styles.tab}
            aria-label={[t.label, t.count, t.alert].filter((x) => x !== undefined && x !== '').join(', ')}
          >
            <span>{t.label}</span>
            {t.count !== undefined && (
              <span className={`${styles.count} ${t.alert ? styles.alert : t.count > 0 ? styles.some : ''}`}>
                {t.count}
              </span>
            )}
            {t.alert && <span className={styles.alertText}>{t.alert}</span>}
          </Tab>
        ))}
      </TabList>
      <TabPanel id={selectedKey} className={styles.panel}>
        {children}
      </TabPanel>
    </AriaTabs>
  );
}
