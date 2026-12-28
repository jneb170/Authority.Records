// The pages the host still serves (Blazor) show this app's menu and frame. The host draws them from two files written here,
// so neither can drift: Shared/menu.json, the menu's sections and entries from navigation.tsx, and wwwroot/css/tokens.css, a
// copy of the design tokens. After a change to either source: `npm run menu`, and commit the files with it.
import { isValidElement, type ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { IncomingCount } from './IncomingCount';
import { InterfaceAlertCount } from './InterfaceAlert';
import { navigation, type NavEntry } from './navigation';

const host = resolve(import.meta.dirname, '../../../Modules.Records.UI');

/** Which of the host's counts stands beside the entry (NavMenu.razor). A new count here needs its own there. */
function countOf(count: ReactNode) {
  if (count === undefined) return undefined;
  if (isValidElement(count) && count.type === IncomingCount) return 'incoming';
  if (isValidElement(count) && count.type === InterfaceAlertCount) return 'interfaces';
  throw new Error('NavMenu.razor does not know this count');
}

const hostEntry = (entry: NavEntry) => ({
  label: entry.label,
  address: entry.to === undefined ? entry.href : `/app${entry.to}`,
  anyOf: entry.anyOf,
  andAnyOf: entry.andAnyOf,
  everyone: entry.everyone,
  demoOnly: entry.demoOnly,
  whenOn: entry.whenOn,
  count: countOf(entry.count),
  icon: renderToStaticMarkup(entry.icon),
});

it("writes the host's menu from this one", async () => {
  const menu = navigation.map((section) => ({
    title: section.title,
    group: section.group,
    entries: section.entries.map(hostEntry),
  }));
  await expect(`${JSON.stringify(menu, null, 2)}\n`).toMatchFileSnapshot(resolve(host, 'Shared/menu.json'));
});

it("gives the host's pages the design tokens", async () => {
  const tokens = readFileSync(resolve(import.meta.dirname, '../theme/tokens.css'), 'utf8');
  await expect(tokens).toMatchFileSnapshot(resolve(host, 'wwwroot/css/tokens.css'));
});
