// The lists a person may set up (roadmap 3.11 PR 9b) against the menu and the screens: every record list of the menu is one, and
// every column that can be left out is a column of its list, under the header it has there. The server's half is held to this file by
// RecordListSettingsTests.cs.
import { navigation } from '../layout/navigation';
import { recordLists, type RecordList } from './recordLists';

const sources = import.meta.glob<string>(
  ['../features/*/*ListScreen.tsx', '../features/vehicles/vehicleColumns.tsx', '../features/*/listSearch.ts'],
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
  const screen = sourceOf(id, /(ListScreen|vehicleColumns)\.tsx$/);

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
    const schema = sourceOf(id, /listSearch\.ts$/);
    expect(schema.includes('...everythingParam')).toBe(list.filterKey !== undefined);
    // The first is the list's own start, and each other one filters.
    expect(list.filters?.map((f) => f.search !== undefined) ?? []).toEqual((list.filters ?? []).map((_, i) => i > 0));
    for (const key of (list.filters ?? []).flatMap((f) => Object.keys(f.search ?? {})))
      expect(schema, `${id}: ${key}`).toContain(`  ${key}: `);
  });
});
