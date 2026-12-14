// Theme (light, dark, or the system's) and density are per-browser preferences. They hold no record data, so they are
// the one thing the app keeps in localStorage (Documents/specs/frontend-shell.md, "Layout and navigation").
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

const themeKey = 'ar.theme';
const densityKey = 'ar.density';
const listeners = new Set<() => void>();
const media = window.matchMedia('(prefers-color-scheme: dark)');

function read<T extends string>(key: string, allowed: readonly T[], fallback: T): T {
  try {
    const value = window.localStorage.getItem(key);
    return allowed.includes(value as T) ? (value as T) : fallback;
  } catch {
    return fallback;
  }
}

function write(key: string, value: string) {
  try {
    window.localStorage.setItem(key, value);
  } catch {
    // Storage blocked (private window): the choice lasts for this page only.
  }
}

let theme = read<ThemeChoice>(themeKey, ['system', 'light', 'dark'], 'system');
let density = read<DensityChoice>(densityKey, ['auto', 'standard', 'comfortable', 'compact'], 'auto');

/** Writes the choices onto <html>, where tokens.css reads them. */
export function applyPreferences() {
  const root = document.documentElement;
  root.dataset.direction = direction;
  root.dataset.theme = theme === 'system' ? (media.matches ? 'dark' : 'light') : theme;
  if (density === 'auto') delete root.dataset.density;
  else root.dataset.density = density;
  listeners.forEach((l) => l());
}

media.addEventListener('change', () => {
  if (theme === 'system') applyPreferences();
});

export function setTheme(value: ThemeChoice) {
  theme = value;
  write(themeKey, value);
  applyPreferences();
}

export function setDensity(value: DensityChoice) {
  density = value;
  write(densityKey, value);
  applyPreferences();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export function usePreferences() {
  const snapshot = useSyncExternalStore(subscribe, () => `${theme}|${density}`);
  const [t, d] = snapshot.split('|') as [ThemeChoice, DensityChoice];
  return { theme: t, density: d };
}
