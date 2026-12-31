import { placesOfRole } from './dailyWork';
import {
  currentEntryOf,
  isCurrentScreen,
  menuGroups,
  navigation,
  onScreen,
  switchedOnOf,
  visibleNavigation,
  type NavEntry,
  type NavGroup,
} from './navigation';

describe('the lists of records', () => {
  // The server says who can open a first list by `RecordListReads` (SettingsCatalog.cs), and FirstListNavigationTests holds it to
  // the menu. CI runs no .NET test for a change of web/ alone, so this one stops it here: change both, then this.
  it('are these, each opened by its own read permission', () => {
    const lists = navigation.flatMap((s) => s.entries).filter((e) => e.recordList);
    expect(lists.map((e) => [e.to, e.anyOf])).toEqual([
      ['/incidents', ['incident.read']],
      ['/arrests', ['arrest.read']],
      ['/citations', ['citation.read']],
      ['/field-contacts', ['fieldcontact.read']],
      ['/calls', ['call.read']],
      ['/names', ['name.read']],
      ['/locations', ['location.read']],
      ['/vehicles', ['vehicle.read']],
      ['/property', ['property.read']],
      ['/evidence', ['evidence.read']],
      ['/warrants', ['warrant.read']],
      ['/protection-orders', ['protection-order.read']],
    ]);
  });
});

describe('visibleNavigation', () => {
  // Without the Personal section (My settings and Help), which everybody has whatever they hold: its own test is the first.
  const sections = (perms: string[], demo = false) =>
    visibleNavigation(perms, demo).filter((s) => s.title !== 'Personal');
  const labels = (perms: string[], demo = false) => sections(perms, demo).flatMap((s) => s.entries.map((e) => e.label));

  it('shows My settings and Help to anybody signed in, a Super user and one who holds nothing too (roadmap 3.11 PR 9a; 1.6, SA-5)', () => {
    for (const perms of [[], ['config.read'], ['incident.read'], ['super.jurisdictions']]) {
      const own = visibleNavigation(perms, false).filter((s) => s.title === 'Personal');
      expect(own.flatMap((s) => s.entries.map((e) => [e.label, e.to]))).toEqual([
        ['My settings', '/settings'],
        ['Help', '/help'],
      ]);
    }
  });

  it('shows “Reports to check” only while the agency has Records check approved reports, to who may check and read incidents (post-MVP item 14)', () => {
    const clerk = ['incident.read', 'incident.records-check'];
    const shown = (perms: string[], on: boolean) =>
      visibleNavigation(perms, false, switchedOnOf(on ? { recordsReviewOn: true } : undefined))
        .flatMap((s) => s.entries)
        .some((e) => e.to === '/incidents/records-check');
    expect(shown(clerk, true)).toBe(true);
    // Off means off, and until the settings are read nothing says it is on.
    expect(shown(clerk, false)).toBe(false);
    expect(labels(clerk)).not.toContain('Reports to check');
    expect(shown(['incident.records-check'], true)).toBe(false);
    expect(shown(['incident.read'], true)).toBe(false);
    expect(switchedOnOf({ recordsReviewOn: false })).toEqual([]);
  });

  it('shows an entry for any of its permissions and drops empty sections', () => {
    expect(labels(['incident.read'])).toEqual(['Incidents']);
    expect(sections(['incident.read']).map((s) => s.title)).toEqual(['Patrol']);
    expect(labels(['charge.seed'])).toEqual(['Charges']);
  });

  it('shows Beats and districts to whoever reads locations, not to one who may only change them', () => {
    expect(labels(['location.read'])).toContain('Beats and districts');
    expect(labels(['admin.geofile'])).not.toContain('Beats and districts');
    // An officer looks a boundary up: beside Locations, not under Administration, which starts folded.
    expect(sections(['location.read']).map((s) => s.title)).toEqual(['Indexes']);
  });

  it('shows Property only to a user who may read the property index, never for writing it alone', () => {
    expect(labels(['property.read'])).toEqual(['Property']);
    expect(labels(['property.write', 'property.delete', 'records.write'])).not.toContain('Property');
  });

  it('shows the NIBRS queue only to a reporter who can read incidents, arrests or citations', () => {
    expect(labels(['nibrs.report'])).not.toContain('NIBRS work queue');
    expect(labels(['incident.read'])).not.toContain('NIBRS work queue');
    expect(labels(['nibrs.report', 'incident.read'])).toContain('NIBRS work queue');
    expect(labels(['nibrs.report', 'arrest.read'])).toContain('NIBRS work queue');
    expect(labels(['nibrs.report', 'citation.read'])).toContain('NIBRS work queue');
    expect(labels(['nibrs.report', 'property.read'])).not.toContain('NIBRS work queue');
  });

  it('shows Cases only to a user who can read cases and incidents, as their screens need both', () => {
    expect(labels(['case.read', 'incident.read'])).toEqual(['Incidents', 'Cases']);
    expect(labels(['case.read'])).not.toContain('Cases');
    expect(labels(['case.read', 'citation.read'])).toEqual(['Citations']);
  });

  it('shows Reports and Analytics in their own section to a holder of reports.run', () => {
    expect(labels(['reports.run'])).toEqual(['Reports', 'Analytics']);
    expect(sections(['reports.run']).map((s) => s.title)).toEqual(['Reports']);
    // Building and officer figures alone open no screen.
    expect(labels(['reports.build', 'reports.officer'])).toEqual([]);
  });

  it('shows Units, Shifts and Personnel in Administration to a holder of admin.org only (1.3R, R23)', () => {
    expect(labels(['admin.org'])).toEqual(['Units', 'Shifts', 'Personnel']);
    expect(sections(['admin.org']).map((s) => [s.group, s.title])).toEqual([['Administration', 'People and access']]);
    // Users, roles and restricted access open none: the structure is admin.org's alone.
    for (const other of ['admin.users', 'admin.roles', 'record.restrict', 'config.read', 'audit.read']) {
      for (const entry of ['Units', 'Shifts']) expect(labels([other])).not.toContain(entry);
      // Whoever reviews access reads the personnel and the roles (PR 7), and changes nothing there.
      expect(labels([other]).includes('Personnel')).toBe(other === 'audit.read');
      expect(labels([other]).includes('Roles')).toBe(other === 'admin.roles' || other === 'audit.read');
    }
  });

  it('shows Modules and Settings by role in Administration to a holder of admin.roles only (1.3R, R23)', () => {
    expect(labels(['admin.roles'])).toEqual(['Roles', 'Settings by role', 'Modules']);
    for (const other of ['admin.org', 'admin.users', 'admin.config', 'config.read', 'audit.read']) {
      for (const entry of ['Settings by role', 'Modules']) expect(labels([other])).not.toContain(entry);
    }
    expect(labels(['admin.users', 'admin.roles'])).toEqual(['Users', 'Roles', 'Settings by role', 'Modules']);
    expect(labels(['admin.org', 'admin.roles'])).toEqual([
      'Roles',
      'Settings by role',
      'Units',
      'Shifts',
      'Personnel',
      'Modules',
    ]);
  });

  it('shows Installation notice and Former administrators under System to Super only (roadmap 1.6, D32; 3.11, D32)', () => {
    expect(labels(['super.jurisdictions'])).toEqual(['Jurisdictions', 'Installation notice', 'Former administrators']);
    for (const other of ['jurisdiction.settings', 'admin.config', 'admin.users', 'config.read', 'super.audit-read']) {
      expect(labels([other])).not.toContain('Installation notice');
      expect(labels([other])).not.toContain('Former administrators');
    }
  });

  it('shows Demo visits to Super only, and only where the demo is offered (roadmap 0.1)', () => {
    const offered = (permission: string, demo: boolean) =>
      visibleNavigation([permission], demo).flatMap((s) => s.entries.map((e) => e.label));
    expect(offered('super.audit-read', true)).toContain('Demo visits');
    expect(offered('super.audit-read', false)).not.toContain('Demo visits');
    for (const other of ['audit.read', 'admin.users', 'jurisdiction.settings', 'super.jurisdictions'])
      expect(offered(other, true)).not.toContain('Demo visits');
  });

  it('shows Interfaces in Administration to a holder of interface.read only (roadmap 1G.0)', () => {
    expect(labels(['interface.read'])).toEqual(['Interfaces']);
    expect(sections(['interface.read']).map((s) => [s.group, s.title])).toEqual([['Administration', 'System']]);
    for (const other of ['interface.configure', 'interface.activate', 'interface.review', 'admin.config']) {
      expect(labels([other])).not.toContain('Interfaces');
    }
  });

  it('shows Public outputs in the Reports section to a holder of reports.public', () => {
    expect(labels(['reports.public'])).toEqual(['Public outputs']);
    expect(sections(['reports.public']).map((s) => s.title)).toEqual(['Reports']);
    expect(labels(['reports.run', 'reports.public'])).toEqual(['Reports', 'Analytics', 'Public outputs']);
  });
});

describe('menuGroups', () => {
  const everything = [
    ...new Set(navigation.flatMap((s) => s.entries).flatMap((e) => [...e.anyOf, ...(e.andAnyOf ?? [])])),
  ];
  const menuOf = (roles: string[], permissions = everything) =>
    menuGroups(visibleNavigation(permissions, false), { roles, permissions });
  const outline = (groups: NavGroup[]) =>
    groups.map((g) => [g.title, g.openAtFirst, g.parts.map((p) => [p.title, p.entries.map((e) => e.label)])]);
  const open = (groups: NavGroup[]) => groups.filter((g) => g.openAtFirst).map((g) => g.title);
  const daily = (groups: NavGroup[]) => groups[0]?.parts.flatMap((p) => p.entries.map((e) => e.label));

  it('puts every entry in its group, alike ones together, for somebody whose role names no place', () => {
    const all = menuGroups(navigation, { roles: [], permissions: everything });
    expect(outline(all)).toEqual([
      ['Daily work', true, [['Daily work', ['Home', 'Search']]]],
      ['Patrol', true, [['Patrol', ['Incidents', 'Arrests', 'Citations', 'Field contacts', 'Calls']]]],
      [
        'Indexes',
        false,
        [['Indexes', ['Names', 'Organizations', 'Locations', 'Beats and districts', 'Vehicles', 'Property']]],
      ],
      ['Investigations', false, [['Investigations', ['Cases', 'Evidence', 'Warrants', 'Protection orders']]]],
      [
        'Records',
        false,
        [
          [
            'Records',
            [
              'Incoming review',
              'Records requests',
              'Reports to check',
              'NIBRS work queue',
              'NIBRS submissions',
              'Possible duplicate names',
              'Duplicate numbers',
              'Location review',
            ],
          ],
        ],
      ],
      ['Reports', false, [['Reports', ['Reports', 'Analytics', 'Public outputs']]]],
      [
        'Administration',
        false,
        [
          ['People and access', ['Users', 'Roles', 'Settings by role', 'Units', 'Shifts', 'Personnel']],
          [
            'Lists and templates',
            ['Picklist items', 'Charges', 'Added fields', 'Narrative templates', 'Entry types', 'Nicknames'],
          ],
          [
            'System',
            [
              'Agency Settings',
              'Letter wording',
              'Name index settings',
              'Location settings',
              'Agencies',
              'Set up an agency',
              'Region settings',
              'Region picklists',
              'Region narrative templates',
              'Modules',
              'Interfaces',
              'Hotkey settings',
              'Read model rebuild',
              'Logs',
            ],
          ],
        ],
      ],
      ['Personal', true, [['Personal', ['My settings', 'Help']]]],
      [
        'System',
        false,
        [['System', ['Jurisdictions', 'Installation notice', 'Former administrators', 'Demo visits', 'System logs']]],
      ],
    ]);
  });

  it('opens with the places of the job, the job’s order, and folds the rest', () => {
    const officer = menuOf(['Officer']);
    expect(daily(officer)).toEqual([
      'Home',
      'Search',
      'Incidents',
      'Arrests',
      'Citations',
      'Field contacts',
      'Calls',
      'Names',
      'Vehicles',
    ]);
    expect(open(officer)).toEqual(['Daily work', 'Personal']);
    // All of Patrol is an officer's daily work, so the group has nothing left to show.
    expect(officer.map((g) => g.title)).not.toContain('Patrol');
    expect(daily(menuOf(['Investigator']))?.slice(0, 4)).toEqual(['Home', 'Search', 'Cases', 'Incidents']);
  });

  it('loses no entry and shows none twice, whatever the role', () => {
    const every = visibleNavigation(everything, false).flatMap((s) => s.entries.map((e) => e.label));
    for (const role of Object.keys(placesOfRole)) {
      const shown = menuOf([role]).flatMap((g) => g.parts.flatMap((p) => p.entries.map((e) => e.label)));
      expect([...shown].sort()).toEqual([...every].sort());
    }
  });

  it('keeps each job’s daily work to a short list', () => {
    for (const places of Object.values(placesOfRole)) expect(places.length).toBeLessThanOrEqual(8);
  });

  it('gives somebody with two roles the places of both, each once', () => {
    expect(daily(menuOf(['EvidenceTechnician', 'Officer']))).toEqual([
      ...(daily(menuOf(['Officer'])) ?? []),
      'Evidence',
      'Property',
    ]);
  });

  it('puts nothing under Daily work that the person may not open', () => {
    const held = ['records.read', 'incident.read'];
    expect(daily(menuOf(['Officer'], held))).toEqual(['Home', 'Search', 'Incidents']);
  });

  it('reads the work of a role the agency made from what it may do', () => {
    const reads = ['records.read', 'incident.read', 'arrest.read', 'name.read', 'evidence.read', 'property.read'];
    expect(daily(menuOf(['custom-1'], [...reads, 'incident.write', 'evidence.custody']))).toEqual([
      'Home',
      'Search',
      'Incidents',
      'Evidence',
      'Property',
    ]);
    // Beside a standard role, the kind of work it brings, and not what that role may write for coverage.
    expect(daily(menuOf(['Command', 'custom-1'], [...reads, 'arrest.write', 'evidence.custody']))).toEqual([
      'Home',
      'Search',
      'Incidents',
      'Evidence',
      'Property',
    ]);
    // An agency's own records role: what comes in, and duplicate names, are its work too, but not beside a standard role.
    const clerk = [...reads, 'incident.write', 'interface.review', 'name.merge'];
    expect(daily(menuOf(['custom-1'], clerk))).toEqual([
      'Home',
      'Search',
      'Incidents',
      'Incoming review',
      'Possible duplicate names',
    ]);
    // Custodian of records is held beside such a role, and brings no places of its own.
    expect(menuOf(['CustodianOfRecords', 'custom-1'], clerk)).toEqual(menuOf(['custom-1'], clerk));
    expect(daily(menuOf(['Auditor', 'custom-1'], clerk))).toEqual(['Home', 'Search', 'Evidence']);
    // One that only reads: its first group is open.
    const reader = menuOf(['custom-1'], reads);
    expect(daily(reader)).toEqual(['Home', 'Search']);
    expect(open(reader)).toEqual(['Daily work', 'Patrol', 'Personal']);
  });

  it('opens the first group for somebody with no daily work here', () => {
    const permissions = ['jurisdiction.agency-setup', 'jurisdiction.settings', 'admin.org'];
    expect(open(menuOf([], permissions))).toEqual(['Administration', 'Personal']);
    expect(open(menuOf([], ['evidence.read', 'admin.org']))).toEqual(['Investigations', 'Personal']);
    expect(open(menuOf(['Super'], ['super.jurisdictions', 'super.audit-read']))).toEqual(['Personal', 'System']);
  });
});

describe('isCurrentScreen', () => {
  const screens = ['/', '/names', '/reports', '/analytics', '/reports/public'];

  it('marks the nearest entry only: Public outputs on its screens, Reports on the rest of /reports', () => {
    expect(isCurrentScreen('/reports/public', '/reports/public/prepared/1', screens)).toBe(true);
    expect(isCurrentScreen('/reports', '/reports/public/prepared/1', screens)).toBe(false);
    expect(isCurrentScreen('/reports', '/reports/standard/clearance', screens)).toBe(true);
    expect(isCurrentScreen('/reports/public', '/reports/standard/clearance', screens)).toBe(false);
    expect(isCurrentScreen('/reports', '/reports/publicity', screens)).toBe(true);
  });

  it('marks Home only on its own page, and an area on its own and deeper pages', () => {
    expect(isCurrentScreen('/', '/', screens)).toBe(true);
    expect(isCurrentScreen('/', '/names', screens)).toBe(false);
    expect(isCurrentScreen('/names', '/names/1', screens)).toBe(true);
    expect(isCurrentScreen('/names', '/namesake', screens)).toBe(false);
  });
});

describe('currentEntryOf', () => {
  const entries: NavEntry[] = [
    { label: 'Names', icon: null, anyOf: [], to: '/names' },
    {
      label: 'Organizations',
      icon: null,
      anyOf: [],
      to: '/organizations',
      also: [{ path: '/names', search: { type: 'Business' } }, { path: '/names/classify' }],
    },
    { label: 'Possible duplicate names', icon: null, anyOf: [], to: '/names/duplicates' },
  ];

  it('picks the entry that names the page among its other screens, by path and search value', () => {
    expect(currentEntryOf(entries, '/names', { type: 'Business', org: 'none' })).toBe('/organizations');
    expect(currentEntryOf(entries, '/names/classify', { page: 2 })).toBe('/organizations');
  });

  it('falls back to the nearest entry by path', () => {
    expect(currentEntryOf(entries, '/names', {})).toBe('/names');
    expect(currentEntryOf(entries, '/names', { type: 'Person' })).toBe('/names');
    expect(currentEntryOf(entries, '/names/abc', { type: 'Business' })).toBe('/names');
    expect(currentEntryOf(entries, '/names/duplicates', {})).toBe('/names/duplicates');
    expect(currentEntryOf(entries, '/incidents', {})).toBeUndefined();
  });

  it('keeps Organizations current from its list through a new organization and the classify screen', () => {
    const menu = navigation.flatMap((section) => section.entries);
    expect(currentEntryOf(menu, '/names', { type: 'Business' })).toBe('/organizations');
    expect(currentEntryOf(menu, '/names/new', { type: 'Business' })).toBe('/organizations');
    expect(currentEntryOf(menu, '/names/classify', {})).toBe('/organizations');
    expect(currentEntryOf(menu, '/names/new', {})).toBe('/names');
  });

  it('matches a search value only as the same text', () => {
    expect(onScreen({ path: '/names', search: { type: 'Business' } }, '/names', { type: ['Business'] })).toBe(false);
  });
});
