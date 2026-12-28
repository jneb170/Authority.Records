// My settings (roadmap 3.11 PR 9a, D25 to D30): what the signed-in user chose for themselves, the same in every agency they
// work in: the theme and density a device starts with, the screen they start on, what their home page shows, what their record lists show and start with, their keyboard shortcuts, and the narrative
// templates they keep for themselves. The server is the authority on each.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { mySettingsQuery } from '../../api/mySettings';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { DisplaySection } from './DisplaySection';
import { HomeSection } from './HomeSection';
import { ListsSection } from './ListsSection';
import { ShortcutsSection } from './ShortcutsSection';
import { SignInSection } from './SignInSection';
import { StartingScreenSection } from './StartingScreenSection';
import { TemplatesSection } from './TemplatesSection';
import styles from './mySettings.module.css';

export function MySettingsScreen() {
  const { data, error } = useQuery(mySettingsQuery);

  useEffect(() => {
    document.title = 'My settings — Authority Records';
  }, []);

  return (
    <>
      <PageHeader title="My settings" meta="Yours alone, and the same in every agency you work in" />
      <div className={styles.sections}>
        <SignInSection />
        {data ? (
          <>
            {!data.canSave && (
              <StatusMessage kind="info" title="Settings can&rsquo;t be saved here">
                This demo account is shared by several visitors, so it keeps no settings of its own. A theme or density
                you choose in the menu stays on this device.
              </StatusMessage>
            )}
            <DisplaySection mine={data} />
            <StartingScreenSection mine={data} />
            <HomeSection mine={data} />
            <ListsSection mine={data} />
            <ShortcutsSection mine={data} />
            <TemplatesSection />
          </>
        ) : error ? (
          <ProblemMessage error={error} action="Could not load your settings" />
        ) : (
          <p role="status">Loading your settings…</p>
        )}
      </div>
    </>
  );
}
