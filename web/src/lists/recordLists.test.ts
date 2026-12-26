// The lists a person may set up (roadmap 3.11 PR 9b) against the menu and the screens: every record list of the menu is one, and
// every column that can be left out is a column of its list, under the header it has there. The server's half is held to this file by
// RecordListSettingsTests.cs.
import { navigation } from '../layout/navigation';
import { arrestListSearch } from '../features/arrests/listSearch';
import { callListSearch } from '../features/calls/listSearch';
import { citationListSearch } from '../features/citations/listSearch';
import { fieldContactListSearch } from '../features/field-contacts/listSearch';
import { listSearch as incidentListSearch } from '../features/incidents/listSearch';
import { protectionOrderListSearch } from '../features/protection-orders/listSearch';
import { warrantListSearch } from '../features/warrants/listSearch';
import { recordLists, type RecordList } from './recordLists';

const addresses: Partial<Record<string, { parse: (search: object) => object }>> = {
  incidents: incidentListSearch,
  calls: callListSearch,
  arrests: arrestListSearch,
  citations: citationListSearch,
  'field-contacts': fieldContactListSearch,
  warrants: warrantListSearch,
  'protection-orders': protectionOrderListSearch,
};

const sources = import.meta.glob<string>(
  [
    '../features/*/*ListScreen.tsx',
    '../features/vehicles/vehicleColumns.tsx',
    '../features/field-contacts/contactColumns.tsx',
    '../features/*/listSearch.ts',
    '../features/*/routes.tsx',
  ],
  { query: '?raw', import: 'default', eager: true },
);
const sourceOf = (id: string, file: RegExp) =>
  Object.entries(sources)
    .filter(([path]) => path.startsWith(`../features/${id}/`) && file.test(path))
    .map(([, text]) => text)
    .join('\n');

it('are the record lists of the menu', () => {
  const menu = navigation.flatMap((s) => s.entries).filter((e) => e.recordList);
  expect(recordLists.map((l) => l.to).sort()).toEqual(menu.map((e) => e.to).sort());
});

describe.each(recordLists.map((l): [string, RecordList] => [l.id, l]))('%s', (id, list) => {
  const screen = sourceOf(id, /(ListScreen|vehicleColumns|contactColumns)\.tsx$/);

  it('leaves out only columns the screen has, by the header it gives them', () => {
    for (const { id: column, label } of list.columns) {
      const declared = new RegExp(`id: '${column}',(?:\\s*//[^\\n]*)*\\s*header: '([^']+)'`).exec(screen);
      expect(declared?.[1], `${id}: ${column}`).toBe(label);
    }
  });

  it('keeps the columns that name the row and give its status', () => {
    for (const { id: column } of list.columns) {
      const at = screen.indexOf(`id: '${column}'`);
      const rest = screen.slice(at, screen.indexOf('cell:', at));
      expect(rest, `${id}: ${column}`).not.toMatch(/phone: '(title|badge)'|isRowHeader/);
    }
  });

  it('starts only with filters its address takes', () => {
    const address = addresses[id];
    expect(address !== undefined).toBe(list.filterKey !== undefined);
    // The first is the list's own start, and each other one filters.
    expect(list.filters?.map((f) => f.search !== undefined) ?? []).toEqual((list.filters ?? []).map((_, i) => i > 0));
    for (const { search } of list.filters?.slice(1) ?? [])
      expect(address?.parse({ ...search, everything: true })).toMatchObject({ ...search, everything: true });
  });

  // Each list says these itself, so that one that stops doing so fails here, not only where a test opens that list.
  it('opens with what the person chose, and says so where a filter hides records', () => {
    expect(sourceOf(id, /routes\.tsx$/)).toMatch(
      new RegExp(`return openList\\([\\w.]*queryClient, [\\w.]*location, '${id}'\\)`),
    );
    expect(screen).toContain(`useRecordList('${id}')`);
    const tables = screen.match(/<DataTable\b/g)?.length;
    expect(tables).toBeGreaterThan(0);
    expect(screen.match(/hidden=\{hidden\}/g)).toHaveLength(tables ?? 0);
    expect(/everything: everything\(/.test(screen)).toBe(list.filterKey !== undefined);
    expect(screen.includes(`<StartingFilterNote list="${id}"`)).toBe(list.filterKey !== undefined && !list.widens);
  });
});
