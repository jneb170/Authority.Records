// The primary navigation, of this app and of the pages the host still serves: the host's menu
// (Modules.Records.UI/Shared/NavMenu.razor) is drawn from Shared/menu.json, which hostFrame.test.tsx writes from this list
// (`npm run menu` in web/ after a change here). An entry with `to` is a screen in this app; one with `href` is still a
// Blazor page, opened with a full page load (same cookie). When a module's React screen lands, its entry changes
// from `href` to `to`.
import type { ReactNode } from 'react';
import {
  Archive,
  BarChart3,
  Blocks,
  Cable,
  BookOpen,
  ClipboardCheck,
  Clock,
  Contact,
  Briefcase,
  Building,
  Building2,
  Car,
  ChartNoAxesColumn,
  CircleQuestionMark,
  CircleUserRound,
  Database,
  FileCheck,
  FileLock,
  FileWarning,
  FileText,
  FileUp,
  Gavel,
  Globe,
  Hash,
  Home,
  Inbox,
  KeyRound,
  Landmark,
  ListChecks,
  ListOrdered,
  Map as MapIcon,
  Mail,
  MapPin,
  MapPinCheck,
  MapPinned,
  Megaphone,
  MessageCircleQuestionMark,
  MessagesSquare,
  Network,
  Newspaper,
  Package,
  PhoneCall,
  ScrollText,
  Search,
  Settings,
  ShieldAlert,
  ShieldCheck,
  SlidersHorizontal,
  Tags,
  TextCursorInput,
  Ticket,
  UserCog,
  UserX,
  Users,
  UsersRound,
} from 'lucide-react';
import { Permissions } from '../auth/permissions';
import { dailyPlaces } from './dailyWork';
import { IncomingCount } from './IncomingCount';
import { InterfaceAlertCount } from './InterfaceAlert';

/** What an agency switches on that a menu entry waits for (`NavEntry.whenOn`). */
export type SwitchedOn = 'recordsReview';

/** What the agency has switched on, from its settings (GET /agency/settings); nothing until they are read. */
export const switchedOnOf = (settings: { recordsReviewOn?: boolean } | undefined): SwitchedOn[] =>
  settings?.recordsReviewOn ? ['recordsReview'] : [];

export interface NavEntry {
  label: string;
  icon: ReactNode;
  /** Shown beside the label: how much waits there (layout/IncomingCount.tsx). It reads its own number. */
  count?: ReactNode;
  /** Shown when the user holds any of these. Empty for `everyone`. */
  anyOf: string[];
  /** Shown to anybody signed in, whatever they hold: a Super user and a session in no agency too. */
  everyone?: boolean;
  /** When given, the user must also hold any one of these (so the entry needs both groups, each by any-of). */
  andAnyOf?: string[];
  /** A route in this app. */
  to?: string;
  /** A Blazor page, until it moves here. It shows this same menu. */
  href?: string;
  /** Shown only where the server offers the demo (the Test Data page refuses otherwise). */
  demoOnly?: boolean;
  /** Never where /app lands (`landingEntry`): a page opened now and then, not one to start a day on. */
  neverLanding?: boolean;
  /**
   * Shown only while the agency has this switched on (`switchedOn`, from its settings): the page answers "not found"
   * otherwise. `recordsReview`: Records checks approved reports (post-MVP item 14). Never where /app lands.
   */
  whenOn?: SwitchedOn;
  /**
   * A list of records, which "First list" as a starting screen can mean (layout/startingScreen.ts). The server names the
   * permissions that open one (`RecordListReads`, SettingsCatalog.cs), and a test holds the two together
   * (FirstListNavigationTests.cs). Not Cases: they need incident.read too, so Incidents always comes before them.
   */
  recordList?: true;
  /**
   * Other screens this entry is current on, nearer than any entry's own path: Organizations is a redirect to the Names
   * list of organizations, so it is current there, on a new organization started from it and on the classify screen,
   * not Names.
   */
  also?: NavScreen[];
}

/** A screen by its path (exactly) and the search values it must carry. */
export interface NavScreen {
  path: string;
  search?: Record<string, string>;
}

export interface NavSection {
  title: string;
  /** The group this section is a part of, beside the parts next to it. Without one it is a group by itself. */
  group?: string;
  entries: NavEntry[];
}

/** What the menu folds and unfolds under one heading: a section, or the parts that name the same `group`. */
export interface NavGroup {
  title: string;
  parts: NavSection[];
  /** Whether it is open for somebody who has neither folded nor opened it (layout/menuFolds.ts). */
  openAtFirst: boolean;
}

const daily = 'Daily work';
const administration = 'Administration';
const personal = 'Personal';

const icon = (Icon: typeof Home) => <Icon aria-hidden="true" />;

export const navigation: NavSection[] = [
  {
    // The menu puts the places of the person's own job under these two (`menuGroups`, layout/dailyWork.ts).
    title: daily,
    entries: [
      { label: 'Home', icon: icon(Home), anyOf: [Permissions.recordsRead], to: '/' },
      // Roadmap 1.14: one box over the indices and reports, under records.read (D17); each group needs its own read.
      { label: 'Search', icon: icon(Search), anyOf: [Permissions.recordsRead], to: '/search' },
    ],
  },
  {
    // What officers bring in, and the calls it starts from.
    title: 'Patrol',
    entries: [
      {
        label: 'Incidents',
        icon: icon(FileText),
        anyOf: [Permissions.incidentRead],
        to: '/incidents',
        recordList: true,
      },
      { label: 'Arrests', icon: icon(Gavel), anyOf: [Permissions.arrestRead], to: '/arrests', recordList: true },
      { label: 'Citations', icon: icon(Ticket), anyOf: [Permissions.citationRead], to: '/citations', recordList: true },
      // Stops, detentions and other contacts (roadmap 1.17): React screens only.
      {
        label: 'Field contacts',
        icon: icon(MessagesSquare),
        anyOf: [Permissions.fieldContactRead],
        to: '/field-contacts',
        recordList: true,
      },
      // The interface engine's inbound side (roadmap 1G.0 PR 8): what dispatch sent, and what of it waits for a person.
      { label: 'Calls', icon: icon(PhoneCall), anyOf: [Permissions.callRead], to: '/calls', recordList: true },
    ],
  },
  {
    // What the reports point to: one record for each person, place and thing.
    title: 'Indexes',
    entries: [
      { label: 'Names', icon: icon(Users), anyOf: [Permissions.nameRead], to: '/names', recordList: true },
      // Roadmap 1.13 PR 5a: the Names list of organizations (an organization is a name, D1), under name.read as Names.
      {
        label: 'Organizations',
        icon: icon(Building),
        anyOf: [Permissions.nameRead],
        to: '/organizations',
        also: [
          { path: '/names', search: { type: 'Business' } },
          { path: '/names/new', search: { type: 'Business' } },
          { path: '/names/classify' },
        ],
      },
      { label: 'Locations', icon: icon(MapPin), anyOf: [Permissions.locationRead], to: '/locations', recordList: true },
      // The agency's beats and districts (roadmap 1.12 PR 9): anyone who reads locations looks up a boundary, so it
      // is here and not under Administration; admin.geofile changes them.
      {
        label: 'Beats and districts',
        icon: icon(MapIcon),
        anyOf: [Permissions.locationRead],
        to: '/admin/areas',
      },
      // A new module: React screens only, no Blazor page (roadmap 1.9).
      { label: 'Vehicles', icon: icon(Car), anyOf: [Permissions.vehicleRead], to: '/vehicles', recordList: true },
      // A new module: React screens only, no Blazor page (roadmap 1.10).
      { label: 'Property', icon: icon(Package), anyOf: [Permissions.propertyRead], to: '/property', recordList: true },
    ],
  },
  {
    title: 'Investigations',
    entries: [
      // A case shows its incident: the case screens need incident.read too (cases/routes.tsx), as the classic menu's link did.
      {
        label: 'Cases',
        icon: icon(Briefcase),
        anyOf: [Permissions.caseRead],
        andAnyOf: [Permissions.incidentRead],
        to: '/cases',
      },
      // A new module: React screens only, no Blazor page (roadmap 1.11).
      { label: 'Evidence', icon: icon(Archive), anyOf: [Permissions.evidenceRead], to: '/evidence', recordList: true },
      // A new module: React screens only, no Blazor page (roadmap 1.16).
      {
        label: 'Warrants',
        icon: icon(FileWarning),
        anyOf: [Permissions.warrantRead],
        to: '/warrants',
        recordList: true,
      },
      {
        label: 'Protection orders',
        icon: icon(ShieldAlert),
        anyOf: [Permissions.protectionOrderRead],
        to: '/protection-orders',
        recordList: true,
      },
    ],
  },
  {
    // The records office's own work.
    title: 'Records',
    entries: [
      {
        label: 'Incoming review',
        icon: icon(Inbox),
        count: <IncomingCount />,
        anyOf: [Permissions.interfaceReview],
        to: '/incoming',
        // The import is the reviewers' too, and one of them may not read calls.
        also: [{ path: '/calls/import' }],
      },
      // A new module: React screens only, no Blazor page (roadmap 1.19). The public information request log.
      { label: 'Records requests', icon: icon(FileLock), anyOf: [Permissions.releaseRead], to: '/release' },
      {
        // Records' check of approved reports (post-MVP item 14): only where the agency has it on, for who may check and
        // read incidents. React only.
        label: 'Reports to check',
        icon: icon(FileCheck),
        anyOf: [Permissions.incidentRecordsCheck],
        andAnyOf: [Permissions.incidentRead],
        to: '/incidents/records-check',
        whenOn: 'recordsReview',
      },
      {
        // The queue lists only reports of records the reader may open: without any record read it is always empty.
        label: 'NIBRS work queue',
        icon: icon(ClipboardCheck),
        anyOf: [Permissions.nibrsReport],
        andAnyOf: [Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead],
        to: '/nibrs/queue',
      },
      {
        // The agency's monthly NIBRS submissions (roadmap 1.15): the batch, its counts and status, under nibrs.report;
        // preparing and sending them is nibrs.submit's, offered on the screens. React only.
        label: 'NIBRS submissions',
        icon: icon(FileUp),
        anyOf: [Permissions.nibrsReport],
        to: '/nibrs/submissions',
      },
      {
        label: 'Possible duplicate names',
        icon: icon(UsersRound),
        anyOf: [Permissions.nameMerge],
        to: '/names/duplicates',
      },
      {
        // Roadmap 3.10: numbers shared since before the server refused a second use.
        label: 'Duplicate numbers',
        icon: icon(Hash),
        anyOf: [Permissions.incidentCorrectNumber],
        to: '/record-numbers/duplicates',
      },
      // Roadmap 1.12 PR 8b (D28). No count beside it: each count would read the whole index and be a row of the audit log.
      {
        label: 'Location review',
        icon: icon(MapPinCheck),
        anyOf: [Permissions.locationWrite],
        to: '/locations/review',
      },
    ],
  },
  {
    // A new module: React screens only (roadmap 1.21): the reports and analytics (reports.run), and the media blotter and
    // public statistics (reports.public), which leave the agency.
    title: 'Reports',
    entries: [
      { label: 'Reports', icon: icon(BarChart3), anyOf: [Permissions.reportsRun], to: '/reports' },
      { label: 'Analytics', icon: icon(ChartNoAxesColumn), anyOf: [Permissions.reportsRun], to: '/analytics' },
      { label: 'Public outputs', icon: icon(Newspaper), anyOf: [Permissions.reportsPublic], to: '/reports/public' },
    ],
  },
  {
    title: 'People and access',
    group: administration,
    entries: [
      { label: 'Users', icon: icon(UserCog), anyOf: [Permissions.adminUsers], to: '/admin/users' },
      // Read-only to whoever reviews access (1.3R PR 7).
      { label: 'Roles', icon: icon(ShieldCheck), anyOf: [Permissions.adminRoles, Permissions.auditRead], to: '/admin/roles' },
      // What the agency gives the people of each role, and the roles' order (roadmap 3.11 PR 11): React only, beside the Roles
      // screens (1.3R PR 6), whose list links to it.
      {
        label: 'Settings by role',
        icon: icon(ListOrdered),
        anyOf: [Permissions.adminRoles],
        to: '/admin/roles/settings',
        neverLanding: true,
      },
      // New screens: React only (1.3R, R19). The agency's structure stays with admin.org (R23); whoever reviews access reads its people.
      { label: 'Units', icon: icon(Network), anyOf: [Permissions.adminOrg], to: '/admin/units' },
      { label: 'Shifts', icon: icon(Clock), anyOf: [Permissions.adminOrg], to: '/admin/shifts' },
      { label: 'Personnel', icon: icon(Contact), anyOf: [Permissions.adminOrg, Permissions.auditRead], to: '/admin/personnel' },
    ],
  },
  {
    title: 'Lists and templates',
    group: administration,
    entries: [
      // The Picklists screens (classic retirement B5).
      {
        label: 'Picklist items',
        icon: icon(ListChecks),
        anyOf: [Permissions.adminPicklists],
        to: '/admin/picklists',
      },
      // The Charges screen (classic retirement B5b).
      {
        label: 'Charges',
        icon: icon(BookOpen),
        anyOf: [Permissions.chargeSeed, Permissions.adminCharges],
        to: '/admin/charges',
      },
      // A new module: a React screen only (roadmap 4.11). Offered on the demo alone until a public copy of a report can hold what an
      // agency's own fields ask (its PR 5): the server refuses every other agency.
      {
        label: 'Added fields',
        icon: icon(TextCursorInput),
        anyOf: [Permissions.adminConfig],
        to: '/admin/added-fields',
        demoOnly: true,
      },
      // A new module: React screens only (roadmap 2.4). Managed with admin.picklists, as the agency's picklists are.
      {
        label: 'Narrative templates',
        icon: icon(FileText),
        anyOf: [Permissions.adminPicklists],
        to: '/narrative-templates',
      },
      // A new module: a React screen only (roadmap 4.13, entry by type, E6). Managed with admin.picklists, as narrative templates are.
      {
        label: 'Entry types',
        icon: icon(MessageCircleQuestionMark),
        anyOf: [Permissions.adminPicklists],
        to: '/entry-types',
      },
      { label: 'Nicknames', icon: icon(Tags), anyOf: [Permissions.adminNameIndex], href: '/admin/nicknames' },
    ],
  },
  {
    title: 'System',
    group: administration,
    entries: [
      {
        label: 'Agency Settings',
        icon: icon(Settings),
        anyOf: [Permissions.adminConfig],
        href: '/admin/configurations',
      },
      {
        label: 'Letter wording',
        icon: icon(Mail),
        anyOf: [Permissions.adminConfig],
        to: '/release/letter-wording',
        // Opened now and then, when the agency's attorney has looked at a letter: not where a day starts.
        neverLanding: true,
      },
      {
        label: 'Name index settings',
        icon: icon(SlidersHorizontal),
        anyOf: [Permissions.adminNameIndex],
        href: '/admin/name-index-settings',
      },
      {
        label: 'Location settings',
        icon: icon(MapPinned),
        anyOf: [Permissions.adminConfig],
        href: '/admin/location-settings',
      },
      { label: 'Agencies', icon: icon(Building2), anyOf: [Permissions.adminAgencies], href: '/admin/agencies' },
      { label: 'Set up an agency', icon: icon(Building), anyOf: [Permissions.agencySetUp], to: '/agencies/setup' },
      // What the region's agencies start from (roadmap 3.11): a jurisdiction administrator's, never an agency role's.
      {
        label: 'Region settings',
        icon: icon(Landmark),
        anyOf: [Permissions.jurisdictionSettings],
        to: '/region/settings',
      },
      {
        label: 'Region picklists',
        icon: icon(ListChecks),
        anyOf: [Permissions.jurisdictionSettings],
        to: '/region/picklists',
      },
      {
        label: 'Region narrative templates',
        icon: icon(FileText),
        anyOf: [Permissions.jurisdictionSettings],
        to: '/region/narrative-templates',
      },
      // The agency's modules and their unit limits stay with admin.roles (R23).
      { label: 'Modules', icon: icon(Blocks), anyOf: [Permissions.adminRoles], to: '/admin/modules' },
      // The interface engine's connections (roadmap 1G.0 PR 6): React only.
      {
        label: 'Interfaces',
        icon: icon(Cable),
        anyOf: [Permissions.interfaceRead],
        to: '/admin/interfaces',
        // How many live connections have a problem that has lasted (PR 9).
        count: <InterfaceAlertCount />,
      },
      { label: 'Hotkey settings', icon: icon(KeyRound), anyOf: [Permissions.adminConfig], href: '/admin/hotkeys' },
      {
        label: 'Read model rebuild',
        icon: icon(Database),
        anyOf: [Permissions.adminMaintenance],
        href: '/admin/read-model-rebuild',
      },
      { label: 'Logs', icon: icon(ScrollText), anyOf: [Permissions.auditRead], href: '/admin/logs' },
    ],
  },
  {
    // The signed-in user's own settings (roadmap 3.11, D30): their default theme and density, and their shortcuts.
    title: personal,
    entries: [
      {
        label: 'My settings',
        icon: icon(CircleUserRound),
        anyOf: [],
        everyone: true,
        to: '/settings',
        neverLanding: true,
      },
      // The guides (roadmap 1.6, SA-5): React only, and for anybody signed in.
      { label: 'Help', icon: icon(CircleQuestionMark), anyOf: [], everyone: true, to: '/help', neverLanding: true },
    ],
  },
  {
    // A Super user's, who works in no agency.
    title: 'System',
    entries: [
      {
        label: 'Jurisdictions',
        icon: icon(Building2),
        anyOf: [Permissions.superJurisdictions],
        href: '/super/jurisdictions',
      },
      {
        label: 'Installation notice',
        icon: icon(Megaphone),
        anyOf: [Permissions.superJurisdictions],
        to: '/installation-notice',
        neverLanding: true,
      },
      // The narrative templates they left (roadmap 3.11, D32).
      {
        label: 'Former administrators',
        icon: icon(UserX),
        anyOf: [Permissions.superJurisdictions],
        to: '/former-administrators',
        neverLanding: true,
      },
      // Who has tried the public demo (roadmap 0.1), so on its installation only.
      {
        label: 'Demo visits',
        icon: icon(Globe),
        anyOf: [Permissions.superAuditRead],
        to: '/demo-visits',
        demoOnly: true,
        neverLanding: true,
      },
      { label: 'System logs', icon: icon(ScrollText), anyOf: [Permissions.superAuditRead], href: '/super/logs' },
    ],
  },
];

/**
 * Whether the screen at `to` is the current page at `pathname` (relative to /app): the path is it or under it, and no
 * other entry of the menu (`screens`) is nearer, so on /reports/public only Public outputs is current, not Reports.
 */
export function isCurrentScreen(to: string, pathname: string, screens: readonly string[]): boolean {
  const under = (path: string, entry: string) => path === entry || path.startsWith(`${entry}/`);
  if (to === '/') return pathname === '/';
  if (!under(pathname, to)) return false;
  return !screens.some((other) => other !== to && under(other, to) && under(pathname, other));
}

/** Whether the page at `pathname` with its `search` is `screen`: the same path, and each search value it names. */
export function onScreen(screen: NavScreen, pathname: string, search: Readonly<Record<string, unknown>>): boolean {
  return (
    pathname === screen.path &&
    Object.entries(screen.search ?? {}).every(
      ([key, value]) => typeof search[key] === 'string' && search[key] === value,
    )
  );
}

/**
 * The `to` of the one entry that is current: an entry naming the page among its `also` screens, else the nearest entry
 * by path (`isCurrentScreen`); undefined when none is.
 */
export function currentEntryOf(
  entries: readonly NavEntry[],
  pathname: string,
  search: Readonly<Record<string, unknown>>,
): string | undefined {
  const screens = entries.flatMap((entry) => (entry.to ? [entry.to] : []));
  const claimed = entries.find((entry) => entry.to && entry.also?.some((screen) => onScreen(screen, pathname, search)));
  if (claimed) return claimed.to;
  return screens.find((to) => isCurrentScreen(to, pathname, screens));
}

/** The sections and entries this user may see; empty sections are dropped. */
export function visibleNavigation(
  permissions: readonly string[],
  demoOffered: boolean,
  switchedOn: readonly SwitchedOn[] = [],
): NavSection[] {
  return navigation
    .map((section) => ({
      ...section,
      entries: section.entries.filter(
        (e) =>
          entryAllowed(e, permissions) &&
          (!e.demoOnly || demoOffered) &&
          (e.whenOn === undefined || switchedOn.includes(e.whenOn)),
      ),
    }))
    .filter((section) => section.entries.length > 0);
}

/** An entry's address: its screen here, or its page on the host. */
export const addressOf = (entry: NavEntry) => entry.to ?? entry.href ?? '';

/**
 * The menu's groups, from the sections a user sees. Daily work comes first: Home, Search and the places of the person's own
 * job (`dailyPlaces`), taken out of their groups, so that each place is in the menu once. The other groups start folded, one
 * press away, but Personal. Somebody whose roles name no place here (an agency's own role that only reads, Super) finds the
 * first of the other groups open instead. The host's menu does the same (`HostMenu.Groups`).
 */
export function menuGroups(
  sections: readonly NavSection[],
  { roles, permissions }: { roles: readonly string[]; permissions: readonly string[] },
): NavGroup[] {
  const places = dailyPlaces(roles, permissions);
  const theirs = sections
    .filter((section) => section.title !== daily)
    .flatMap((section) => section.entries)
    .filter((entry) => places.includes(addressOf(entry)))
    .sort((a, b) => places.indexOf(addressOf(a)) - places.indexOf(addressOf(b)));
  const first = [...(sections.find((section) => section.title === daily)?.entries ?? []), ...theirs];
  const groups: { title: string; parts: NavSection[] }[] = first.length
    ? [{ title: daily, parts: [{ title: daily, entries: first }] }]
    : [];
  for (const section of sections) {
    const entries = section.entries.filter((entry) => !first.includes(entry));
    if (entries.length === 0) continue;
    const title = section.group ?? section.title;
    const last = groups.at(-1);
    if (section.group && last?.title === title) last.parts.push({ ...section, entries });
    else groups.push({ title, parts: [{ ...section, entries }] });
  }
  const opened = theirs.length ? undefined : groups.find((g) => g.title !== daily && g.title !== personal);
  return groups.map((g) => ({ ...g, openAtFirst: g.title === daily || g.title === personal || g === opened }));
}

/** Whether the permissions satisfy the entry's rule: any of `anyOf`, and, where given, any of `andAnyOf` too. */
export function entryAllowed(entry: NavEntry, permissions: readonly string[]): boolean {
  if (entry.everyone) return true;
  return (
    entry.anyOf.some((p) => permissions.includes(p)) &&
    (!entry.andAnyOf || entry.andAnyOf.some((p) => permissions.includes(p)))
  );
}
