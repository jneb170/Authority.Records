// The signed-in layout: AppFrame with the user's navigation, agency (AgencySwitcher), user menu and preferences.
import { useEffect, type ReactNode } from 'react';
import { Link, useRouter, useRouterState } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ExternalLink, LogOut, Monitor, Moon, Sun } from 'lucide-react';
import { signInOptionsQuery, signOutAskingFirst, useSession, type CurrentUser } from '../auth/session';
import { startSessionLock } from '../auth/sessionLock';
import { Button } from '../components/Button';
import { SelectField } from '../components/fields';
import { setDensity, setTheme, usePreferences, type DensityChoice, type ThemeChoice } from '../theme/preferences';
import { AgencyChangedNotice, AgencyLinkPrompt } from './AgencyChangedNotice';
import { AgencySwitcher } from './AgencySwitcher';
import { AppFrame, NavSectionList, frameStyles, useCloseNavDrawer } from './AppFrame';
import { CommandPalette } from './CommandPalette';
import { LockScreen } from './LockScreen';
import { InstallationNoticeBanner, MaintenanceBanner } from './MaintenanceBanner';
import { useNoticesOnNavigate } from './maintenanceNotice';
import { NoAgencyBanner } from './NoAgencyBanner';
import { worksInAgency } from './noAgency';
import { SessionWarning } from './SessionWarning';
import { WhatsNewPanel } from './WhatsNewPanel';
import { currentEntryOf, visibleNavigation } from './navigation';
import styles from './AppShell.module.css';

export function AppShell({ children }: { children: ReactNode }) {
  const user = useSession().data;
  // Signed out a moment ago (this tab or another): render nothing while the app moves to the sign-in screen.
  if (!user) return null;
  return <SignedInShell user={user}>{children}</SignedInShell>;
}

function SignedInShell({ user, children }: { user: CurrentUser; children: ReactNode }) {
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  const search: Readonly<Record<string, unknown>> = useRouterState({
    select: (s) => s.location.search as Record<string, unknown>,
  });
  const router = useRouter();
  const queryClient = useQueryClient();
  const initials = (user.displayName ?? user.email ?? '?')
    .split(/\s+/)
    .map((w) => w[0])
    .join('')
    .slice(0, 2)
    .toUpperCase();

  // The idle lock (roadmap 1.5 PR 3a and 3b): input reported to the server, the warnings, and the lock screen over the
  // page at the lock.
  useEffect(() => startSessionLock(), [user.userId]);

  useNoticesOnNavigate(user);

  const { data: signInOptions } = useQuery(signInOptionsQuery);
  // A session in no agency (a Super user, an agency deactivated, a jurisdiction administrator with none active): the
  // shell does not ask for the agency's settings or maintenance notice, which the server refuses the first two (classic
  // B0, D10) and answers the third with no agency's defaults, and shows the classic agency banner's message instead
  // (layout/noAgency.ts). Settings a screen has read stay in use (the third's home page reads them). The notice for every
  // agency (roadmap 1.6, D32) belongs to none, so the third is shown it, and Super through a request of its own.
  const inAgency = worksInAgency(user);
  const sections = visibleNavigation(user.permissions, signInOptions?.demoSignIn ?? false);
  const current = currentEntryOf(
    sections.flatMap((section) => section.entries),
    pathname,
    search,
  );
  const nav = sections.map((section) => (
    <NavSectionList key={section.title} title={section.title}>
      {section.entries.map((entry) => (
        <li key={entry.label}>
          {entry.to ? (
            <AppNavLink to={entry.to} current={entry.to === current}>
              {entry.icon}
              <span>{entry.label}</span>
              {entry.count}
            </AppNavLink>
          ) : (
            <a href={entry.href} className={frameStyles.navLink}>
              {entry.icon}
              <span>
                {entry.label} <span className="sr-only">(classic view)</span>
              </span>
              <ExternalLink aria-hidden="true" />
            </a>
          )}
        </li>
      ))}
    </NavSectionList>
  ));

  return (
    <>
      <AppFrame
        currentPath={pathname}
        nav={
          <>
            {nav}
            <div className={styles.navPreferences}>
              <Preferences />
            </div>
            {/* No "classic view" entry: the classic home is gone, and the site's root redirects here (classic retirement
                A1b). Each area still on a classic page is its own entry above, marked "(classic view)". */}
          </>
        }
        header={
          <>
            <AgencySwitcher user={user} />
            <CommandPalette sections={sections} inAgency={inAgency} />
            <div className={`${frameStyles.user} ${styles.user}`}>
              <span className={frameStyles.avatar} aria-hidden="true">
                {initials}
              </span>
              <span className={frameStyles.userText}>
                <span className={frameStyles.userName}>{user.displayName ?? user.email}</span>
                <span className={frameStyles.userRole}>{user.roles.join(', ')}</span>
              </span>
            </div>
            <Button variant="quiet" onPress={() => signOutAskingFirst(queryClient, router)} aria-label="Sign out">
              <LogOut aria-hidden="true" />
              <span className={styles.signOutText}>Sign out</span>
            </Button>
          </>
        }
        banner={
          <>
            {user.isDemoUser && (
              <div className={styles.demo} role="status">
                You are using the public demo as a visitor at a fictional agency. All people and records are made up.
                Open a record in a second browser to see record locking.
              </div>
            )}
            <NoAgencyBanner user={user} />
            <InstallationNoticeBanner user={user} />
            {inAgency && <MaintenanceBanner />}
            <SessionWarning inAgency={inAgency} />
          </>
        }
      >
        {children}
        <WhatsNewPanel userId={user.userId} />
        {/* Classic B0: the notice for an editing tab whose session moved (D17), and a link's agency (D21). */}
        <AgencyChangedNotice user={user} />
        <AgencyLinkPrompt user={user} />
      </AppFrame>
      {/* Over the whole viewport, header and portals included (roadmap 1.5 PR 3b). */}
      <LockScreen user={user} />
    </>
  );
}

/** A navigation link to a screen in this app. It closes the drawer (52 rem and below) when followed. */
function AppNavLink({ to, current, children }: { to: string; current: boolean; children: ReactNode }) {
  const close = useCloseNavDrawer();
  return (
    // The current page is one entry (currentEntryOf): an entry naming the page among its `also` screens, else the
    // nearest entry by path, not every entry the path is under: on /reports/public only Public outputs, not Reports, on
    // /names/duplicates only Possible duplicate names, and on /names?type=Business Organizations. The router marks a link
    // aria-current itself whenever the path is under it, so it is asked to only on its exact path, where the nearest
    // entry is that link anyway.
    <Link
      to={to}
      activeOptions={{ exact: true }}
      className={frameStyles.navLink}
      aria-current={current ? 'page' : undefined}
      onClick={close}
    >
      {children}
    </Link>
  );
}

const themeIcons: Record<ThemeChoice, ReactNode> = {
  system: <Monitor aria-hidden="true" />,
  light: <Sun aria-hidden="true" />,
  dark: <Moon aria-hidden="true" />,
};

function Preferences() {
  const { theme, density } = usePreferences();
  return (
    <div className={styles.preferences} role="group" aria-label="Display">
      <span className={styles.themeIcon}>{themeIcons[theme]}</span>
      <SelectField
        label="Theme"
        className={styles.preference}
        options={[
          { id: 'system', label: 'System' },
          { id: 'light', label: 'Light' },
          { id: 'dark', label: 'Dark' },
        ]}
        selectedKey={theme}
        onSelectionChange={(k) => setTheme(k as ThemeChoice)}
      />
      <SelectField
        label="Density"
        className={styles.preference}
        options={[
          { id: 'auto', label: 'Automatic' },
          { id: 'standard', label: 'Standard' },
          { id: 'comfortable', label: 'Touch' },
          { id: 'compact', label: 'Compact' },
        ]}
        selectedKey={density}
        onSelectionChange={(k) => setDensity(k as DensityChoice)}
      />
    </div>
  );
}
