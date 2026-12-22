// Spec 1.23, D8: Automatic (nothing stored) writes no data-density, so tokens.css sizes controls for the device; every
// chosen density, Standard included, is written, so a stored Standard keeps the desk sizes on a touch screen.
// preferences.ts reads storage when it loads, so each test stores first and then imports a fresh copy.
import { renderHook } from '@testing-library/react';

// jsdom has no matchMedia; the theme's listener needs one when the module loads.
beforeAll(() => {
  window.matchMedia = vi.fn().mockReturnValue({
    matches: false,
    addEventListener: vi.fn(),
    removeEventListener: vi.fn(),
  }) as unknown as typeof window.matchMedia;
});

async function load(stored: string | null, more: Record<string, string> = {}) {
  vi.resetModules();
  window.localStorage.clear();
  if (stored !== null) window.localStorage.setItem('ar.density', stored);
  for (const [key, value] of Object.entries(more)) window.localStorage.setItem(key, value);
  delete document.documentElement.dataset.density;
  const preferences = await import('./preferences');
  preferences.applyPreferences();
  return preferences;
}

afterEach(() => {
  window.localStorage.clear();
  delete document.documentElement.dataset.density;
});

describe('density', () => {
  it('is Automatic when nothing is stored, and writes no data-density', async () => {
    const { usePreferences } = await load(null);
    expect(document.documentElement.dataset.density).toBeUndefined();
    expect(renderHook(() => usePreferences()).result.current.density).toBe('auto');
  });

  it('keeps a stored Standard and writes data-density="standard"', async () => {
    await load('standard');
    expect(document.documentElement.dataset.density).toBe('standard');
  });

  it.each(['comfortable', 'compact'])('writes a stored %s', async (choice) => {
    await load(choice);
    expect(document.documentElement.dataset.density).toBe(choice);
  });

  it('falls back to Automatic for an unknown stored value', async () => {
    await load('roomy');
    expect(document.documentElement.dataset.density).toBeUndefined();
  });

  it('removes the attribute when Automatic is chosen again, and stores the choice', async () => {
    const { setDensity } = await load('compact');
    setDensity('standard');
    expect(document.documentElement.dataset.density).toBe('standard');
    expect(window.localStorage.getItem('ar.density')).toBe('standard');
    setDensity('auto');
    expect(document.documentElement.dataset.density).toBeUndefined();
    expect(window.localStorage.getItem('ar.density')).toBe('auto');
  });
});

// Roadmap 3.11, D26: this device's own choice, else the user's default from the server, else the product's.
describe("the user's default", () => {
  const inUse = () => ({ ...document.documentElement.dataset });

  it('is in use on a device where nothing was chosen, and is kept for the next first paint', async () => {
    const { setDefaults, usePreferences } = await load(null);
    setDefaults('dark', 'compact');
    expect(inUse()).toMatchObject({ theme: 'dark', density: 'compact' });
    expect(renderHook(() => usePreferences()).result.current).toEqual({ theme: 'dark', density: 'compact' });

    // Another load, with no session yet: the copy, and still no choice of this device's own.
    const copy = { 'ar.theme.default': 'dark', 'ar.density.default': 'compact' };
    expect({ ...window.localStorage }).toEqual(copy);
    await load(null, copy);
    expect(inUse()).toMatchObject({ theme: 'dark', density: 'compact' });
  });

  it("gives way to this device's own choice, System and Automatic included", async () => {
    const { setDefaults } = await load('auto', { 'ar.theme': 'system' });
    setDefaults('dark', 'compact');
    expect(inUse().theme).toBe('light'); // the system's, by the stub above
    expect(inUse().density).toBeUndefined();
  });

  it('gives way to a choice made after it, each on its own', async () => {
    const { setDefaults, setTheme } = await load(null);
    setDefaults('dark', 'compact');
    setTheme('light');
    expect(inUse()).toMatchObject({ theme: 'light', density: 'compact' });
    setDefaults('system', 'comfortable');
    expect(inUse()).toMatchObject({ theme: 'light', density: 'comfortable' });
    expect(window.localStorage.getItem('ar.theme')).toBe('light');
    expect(window.localStorage.getItem('ar.density')).toBeNull();
  });

  it('is replaced as a whole, so nothing stays of the last user', async () => {
    const { setDefaults } = await load(null, { 'ar.theme.default': 'dark', 'ar.density.default': 'compact' });
    // A value this version does not know, and one the server did not send.
    setDefaults('sepia', undefined);
    expect(inUse().theme).toBe('light');
    expect(inUse().density).toBeUndefined();
    expect({ ...window.localStorage }).toEqual({});
  });

  // PR 9a: "Use my default on this device".
  it("is in use again once this device's own choice is taken back, each on its own", async () => {
    const { clearDensity, clearTheme, setDefaults, useDeviceChoices } = await load('compact', { 'ar.theme': 'light' });
    setDefaults('dark', 'comfortable');
    expect(renderHook(() => useDeviceChoices()).result.current).toEqual({ theme: 'light', density: 'compact' });

    clearTheme();
    expect(inUse()).toMatchObject({ theme: 'dark', density: 'compact' });
    expect(renderHook(() => useDeviceChoices()).result.current).toEqual({ theme: null, density: 'compact' });
    clearDensity();
    expect(inUse()).toMatchObject({ theme: 'dark', density: 'comfortable' });
    expect({ ...window.localStorage }).toEqual({ 'ar.theme.default': 'dark', 'ar.density.default': 'comfortable' });
  });
});
