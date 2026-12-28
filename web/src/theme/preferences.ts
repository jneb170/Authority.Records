// Theme (light, dark, or the system's) and density: what this device's user chose on it, else the signed-in user's own
// default from the server, else the product's (roadmap 3.11, D26). Both are kept in localStorage, the default as a copy, so
// the first paint and the sign-in page, which have no session, look the same. They hold no record data
// (Documents/specs/frontend-shell.md, "Layout and navigation").
import { useSyncExternalStore } from 'react';

export type ThemeChoice = 'system' | 'light' | 'dark';
/**
 * `auto` (Automatic, the default) writes no data-density, so tokens.css sizes controls for the device: 44 px and 16 px
 * field text where a touch screen is present, the direction's own sizes elsewhere. Every other choice is written, so a
 * stored `standard` keeps the desk sizes on a touch screen (spec 1.23, D8).
 */
export type DensityChoice = 'auto' | 'standard' | 'comfortable' | 'compact';

/** The visual direction the app ships with (Documents/frontend-prototypes/README.md). A token change, not code. */
export const direction = 'night';

const themes = ['system', 'light', 'dark'] as const satisfies readonly ThemeChoice[];
const densities = ['auto', 'standard', 'comfortable', 'compact'] as const satisfies readonly DensityChoice[];

const themeKey = 'ar.theme';
const densityKey = 'ar.density';
/** The copy of the user's default; the classic pages' theme.js reads the theme's too. */
const defaultOf = (key: string) => `${key}.default`;
const listeners = new Set<() => void>();
const media = window.matchMedia('(prefers-color-scheme: dark)');

const known = <T extends string>(value: string | null | undefined, allowed: readonly T[]): T | null =>
  allowed.find((v) => v === value) ?? null;

function read<T extends string>(key: string, allowed: readonly T[]): T | null {
  try {
    return known(window.localStorage.getItem(key), allowed);
  } catch {
    return null;
  }
}

function write(key: string, value: string | null) {
  try {
    if (value === null) window.localStorage.removeItem(key);
    else window.localStorage.setItem(key, value);
  } catch {
    // Storage blocked (private window): the choice lasts for this page only.
  }
}

// Null where nothing was chosen: a stored 'system' or 'auto' is a choice, and comes before the user's default.
let deviceTheme = read(themeKey, themes);
let deviceDensity = read(densityKey, densities);
let defaultTheme = read(defaultOf(themeKey), themes);
let defaultDensity = read(defaultOf(densityKey), densities);

const themeInUse = (): ThemeChoice => deviceTheme ?? defaultTheme ?? 'system';
const densityInUse = (): DensityChoice => deviceDensity ?? defaultDensity ?? 'auto';

/** Writes what is in use onto <html>, where tokens.css reads it. */
export function applyPreferences() {
  const theme = themeInUse();
  const density = densityInUse();
  const root = document.documentElement;
  root.dataset.direction = direction;
  root.dataset.theme = theme === 'system' ? (media.matches ? 'dark' : 'light') : theme;
  if (density === 'auto') delete root.dataset.density;
  else root.dataset.density = density;
  listeners.forEach((l) => l());
}

media.addEventListener('change', () => {
  if (themeInUse() === 'system') applyPreferences();
});

/** Chosen on this device: in use here from now on, whatever the user's default. */
export function setTheme(value: ThemeChoice) {
  deviceTheme = value;
  write(themeKey, value);
  applyPreferences();
}

/** Chosen on this device: in use here from now on, whatever the user's default. */
export function setDensity(value: DensityChoice) {
  deviceDensity = value;
  write(densityKey, value);
  applyPreferences();
}

/** Takes this device's own theme back: the user's default is in use here again. */
export function clearTheme() {
  deviceTheme = null;
  write(themeKey, null);
  applyPreferences();
}

/** Takes this device's own density back: the user's default is in use here again. */
export function clearDensity() {
  deviceDensity = null;
  write(densityKey, null);
  applyPreferences();
}

/**
 * The signed-in user's defaults, as the server answered: in use where this device has no choice of its own. Always both, so
 * nothing stays of the last user's; a value this version does not know is none.
 */
export function setDefaults(theme: string | null | undefined, density: string | null | undefined) {
  defaultTheme = known(theme, themes);
  defaultDensity = known(density, densities);
  write(defaultOf(themeKey), defaultTheme);
  write(defaultOf(densityKey), defaultDensity);
  applyPreferences();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** What is in use here, whoever chose it. */
export function usePreferences() {
  const snapshot = useSyncExternalStore(subscribe, () => `${themeInUse()}|${densityInUse()}`);
  const [t, d] = snapshot.split('|') as [ThemeChoice, DensityChoice];
  return { theme: t, density: d };
}

/** What was chosen on this device alone, null where nothing was and the user's default is in use. */
export function useDeviceChoices(): { theme: ThemeChoice | null; density: DensityChoice | null } {
  const snapshot = useSyncExternalStore(subscribe, () => `${deviceTheme ?? ''}|${deviceDensity ?? ''}`);
  const [t, d] = snapshot.split('|');
  return { theme: known(t, themes), density: known(d, densities) };
}
