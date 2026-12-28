// The signed-in layout: AppFrame with the user's navigation, agency (AgencySwitcher), user menu and preferences.
import { useEffect, type ReactNode } from 'react';
import { Link, useRouter, useRouterState } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { LogOut } from 'lucide-react';
import { Permissions } from '../auth/permissions';
import { hasPermission, signInOptionsQuery, signOutAskingFirst, useSession, type CurrentUser } from '../auth/session';
import { startSessionLock } from '../auth/sessionLock';
import { Button } from '../components/Button';
import { RecentButton, RecentSkipLink } from '../features/recent/RecentButton';
import { RecentPanel } from '../features/recent/RecentPanel';
import { RecentProvider } from '../features/recent/RecentProvider';
import { UsedRecordLine } from '../features/recent/recordFields';
import { TourGuide } from '../features/tour/TourGuide';
import { AgencyChangedNotice, AgencyLinkPrompt } from './AgencyChangedNotice';
import { AgencySwitcher } from './AgencySwitcher';
import { AppFrame, frameStyles, useCloseNavDrawer } from './AppFrame';
import { CommandPalette } from './CommandPalette';
import { DemoBanner } from './DemoBanner';
import { DisplayPreferences, useDisplayDefaults } from './DisplayPreferences';
import { LockScreen } from './LockScreen';
import { ReauthenticatePrompt } from './ReauthenticatePrompt';
import { InterfaceAlertBanner } from './InterfaceAlert';
import { InstallationNoticeBanner, MaintenanceBanner } from './MaintenanceBanner';
import { useNoticesOnNavigate } from './maintenanceNotice';
import { useMenuFolds } from './menuFolds';
import { MenuFold, NavGroupList } from './NavGroupList';
import { NoAgencyBanner } from './NoAgencyBanner';
import { worksInAgency } from './noAgency';
import { SessionWarning } from './SessionWarning';
import { SignInSettingsBanner } from './SignInSettingsBanner';
import { WhatsNewPanel } from './WhatsNewPanel';
import { useAgencySettings } from '../api/agency';
import { currentEntryOf, menuGroups, switchedOnOf, visibleNavigation } from './navigation';
import styles from './AppShell.module.css';

/** Theme and density, the menu's last fold. */
const displayFold = { title: 'Display', openAtFirst: false };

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

  useNoticesOnNavigate();
  // Here and not beside the controls: the navigation is not on the page while the drawer is closed.
  const display = useDisplayDefaults();

  const { data: signInOptions } = useQuery(signInOptionsQuery);
  // A session in no agency (a Super user, an agency deactivated, a jurisdiction administrator with none active): the
  // shell does not ask for the agency's settings or maintenance notice, which the server refuses the first two (classic
  // B0, D10) and answers the third with no agency's defaults, and shows the classic agency banner's message instead
  // (layout/noAgency.ts). Settings a screen has read stay in use (the third's home page reads them). The notice for every
  // agency (roadmap 1.6, D32) belongs to none, so the third is shown it, and Super through a request of its own.
  const inAgency = worksInAgency(user);
  // Recently opened records (roadmap 5.1) are read like the records themselves.
  const recent = inAgency && hasPermission(user, Permissions.recordsRead);
  // The one entry that waits for a setting (Records checks approved reports): the settings are asked for here only of
  // somebody who could open it, and until they answer the entry is not shown.
  const { data: agencySettings } = useAgencySettings({
    enabled: inAgency && hasPermission(user, Permissions.incidentRecordsCheck),
  });
  const sections = visibleNavigation(
    user.permissions,
    signInOptions?.demoSignIn ?? false,
    switchedOnOf(agencySettings),
  );
  const current = currentEntryOf(
    sections.flatMap((section) => section.entries),
    pathname,
    search,
  );
  const folds = useMenuFolds(user.userId);
  const nav = menuGroups(sections, user).map((group) => {
    const open = folds.isOpen(group);
    return (
      <NavGroupList
        key={group.title}
        group={group}
        open={open}
        onToggle={() => folds.setOpen(group, !open)}
        isCurrent={(entry) => entry.to !== undefined && entry.to === current}
      >
        {(entry) =>
          entry.to ? (
            <AppNavLink to={entry.to} current={entry.to === current}>
              {entry.icon}
              <span>{entry.label}</span>
              {entry.count}
            </AppNavLink>
          ) : (
            <a href={entry.href} className={frameStyles.navLink}>
              {entry.icon}
              <span>{entry.label}</span>
            </a>
          )
        }
      </NavGroupList>
    );
  });

  return (
    <RecentProvider userId={user.userId} hasPanel={recent} takesPeople={hasPermission(user, Permissions.nameWrite)}>
      <AppFrame
        currentPath={pathname}
        nav={
          <>
            {nav}
            {/* Folded like the groups above: chosen once, and My settings has the person's default. */}
            <MenuFold
              title={displayFold.title}
              open={folds.isOpen(displayFold)}
              onToggle={() => folds.setOpen(displayFold, !folds.isOpen(displayFold))}
            >
              {folds.isOpen(displayFold) && (
                <div className={styles.navPreferences}>
                  <DisplayPreferences display={display} />
                </div>
              )}
            </MenuFold>
            {/* No "classic view" entry: the classic home is gone, and the site's root redirects here (classic retirement
                A1b). Each area still on a page the host serves is its own entry above, and that page shows this same menu. */}
          </>
        }
        header={
          <>
            <AgencySwitcher user={user} />
            <CommandPalette sections={sections} inAgency={inAgency} recent={recent} />
            <div className={`${frameStyles.user} ${styles.user}`}>
              <span className={frameStyles.avatar} aria-hidden="true">
                {initials}
              </span>
              <span className={frameStyles.userText}>
                <span className={frameStyles.userName}>{user.displayName ?? user.email}</span>
                <span className={frameStyles.userRole} title={user.roleNames.join(', ')}>
                  {user.roleNames.join(', ')}
                </span>
              </span>
            </div>
            <Button
              variant="quiet"
              className={styles.signOut ?? ''}
              onPress={() => signOutAskingFirst(queryClient, router)}
              aria-label="Sign out"
            >
              <LogOut aria-hidden="true" />
              <span className={styles.signOutText}>Sign out</span>
            </Button>
            {recent && <RecentButton />}
          </>
        }
        banner={
          <>
            {user.isDemoUser && <DemoBanner user={user} pathname={pathname} search={search} />}
            <NoAgencyBanner user={user} />
            <SignInSettingsBanner user={user} />
            <InstallationNoticeBanner user={user} />
            {/* Not for a role whose agency took config.read from it: a refused read is logged, each time the tab is shown. */}
            {inAgency && hasPermission(user, Permissions.configRead) && <MaintenanceBanner />}
            {inAgency && <InterfaceAlertBanner user={user} />}
            <SessionWarning inAgency={inAgency} />
          </>
        }
        side={recent && <RecentPanel />}
        sideSkipLink={recent && <RecentSkipLink />}
      >
        {children}
        <WhatsNewPanel userId={user.userId} />
        {/* Classic B0: the notice for an editing tab whose session moved (D17), and a link's agency (D21). */}
        <AgencyChangedNotice user={user} />
        <AgencyLinkPrompt user={user} />
        {/* The demo's guided tour: the stop a visitor is at, at the end of the bar (features/tour). */}
        <TourGuide user={user} />
        {/* What was put in a form from the Recent panel: read out, and on a phone a line in the bar with Undo. */}
        <UsedRecordLine />
      </AppFrame>
      {/* The password again before an administrator's change (roadmap 1.5 PR 7b), over a dialog that made it too. */}
      <ReauthenticatePrompt user={user} page={pathname} />
      {/* Over the whole viewport, header and portals included (roadmap 1.5 PR 3b). */}
      <LockScreen user={user} />
    </RecentProvider>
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
