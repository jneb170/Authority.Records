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

async function load(stored: string | null) {
  vi.resetModules();
  window.localStorage.clear();
  if (stored !== null) window.localStorage.setItem('ar.density', stored);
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
