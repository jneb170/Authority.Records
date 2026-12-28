// The classic pages' theme.js (Modules.Records.UI/wwwroot/js) and the React app share a device's choice and the copy of the
// user's default (roadmap 3.11, D26), so a page of either looks the same. Runs the script itself.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

const script = readFileSync(resolve(import.meta.dirname, '../../../Modules.Records.UI/wwwroot/js/theme.js'), 'utf8');

function themeWith(stored: Record<string, string>, systemIsDark = false) {
  window.matchMedia = vi
    .fn()
    .mockReturnValue({ matches: systemIsDark, addEventListener: vi.fn() }) as unknown as typeof window.matchMedia;
  window.localStorage.clear();
  for (const [key, value] of Object.entries(stored)) window.localStorage.setItem(key, value);
  // The page's own script, as its <script> runs it.
  new Function(script)();
  return document.documentElement.dataset.theme;
}

afterEach(() => window.localStorage.clear());

it("uses this device's choice, else the user's default, else the system's", () => {
  expect(themeWith({})).toBe('light');
  expect(themeWith({}, true)).toBe('dark');
  expect(themeWith({ 'ar.theme.default': 'dark' })).toBe('dark');
  expect(themeWith({ 'ar.theme.default': 'system' }, true)).toBe('dark');
  expect(themeWith({ 'ar.theme': 'light', 'ar.theme.default': 'dark' })).toBe('light');
  expect(themeWith({ 'ar.theme': 'system', 'ar.theme.default': 'dark' })).toBe('light');
  expect(themeWith({ 'ar.theme': 'sepia', 'ar.theme.default': 'dark' })).toBe('dark');
  expect(themeWith({ 'ar.theme.default': 'sepia' })).toBe('light');
});

it("uses this device's density, else the user's default, and writes none for Automatic, as the app does", () => {
  const densityWith = (stored: Record<string, string>) => {
    themeWith(stored);
    return document.documentElement.dataset.density;
  };
  expect(densityWith({})).toBeUndefined();
  expect(densityWith({ 'ar.density': 'compact' })).toBe('compact');
  expect(densityWith({ 'ar.density.default': 'comfortable' })).toBe('comfortable');
  expect(densityWith({ 'ar.density': 'auto', 'ar.density.default': 'comfortable' })).toBeUndefined();
  expect(densityWith({ 'ar.density': 'tiny', 'ar.density.default': 'compact' })).toBe('compact');
  expect(document.documentElement.dataset.direction).toBe('night');
});
