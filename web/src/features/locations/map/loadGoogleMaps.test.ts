// The loader's own rules, against jsdom: one script per page, a second key refused, a failed script retried, and a
// refused key kept for the page. Each test imports a fresh copy, since the loader keeps its state per page.
type Loader = typeof import('./loadGoogleMaps');

const scripts = () => Array.from(document.head.querySelectorAll<HTMLScriptElement>('script[src*="maps.googleapis"]'));
const fresh = async (): Promise<Loader> => {
  vi.resetModules();
  return import('./loadGoogleMaps');
};
const w = window as unknown as Record<string, unknown>;

afterEach(() => {
  for (const s of scripts()) s.remove();
  delete w.gm_authFailure;
  delete w.__authorityRecordsMapsReady;
  delete w.google;
});

describe('loading Google Maps', () => {
  it('adds one script for the key, with no inline code, and resolves when Google calls back', async () => {
    const { loadGoogleMaps } = await fresh();
    const first = loadGoogleMaps('key-a');
    const again = loadGoogleMaps('key-a');
    expect(again).toBe(first);
    expect(scripts()).toHaveLength(1);
    const src = new URL(scripts()[0]?.src ?? '');
    expect(src.searchParams.get('key')).toBe('key-a');
    expect(src.searchParams.get('callback')).toBe('__authorityRecordsMapsReady');
    w.google = { maps: { marker: 'stub' } };
    (w.__authorityRecordsMapsReady as () => void)();
    await expect(first).resolves.toEqual({ marker: 'stub' });
  });

  it('refuses a second key in the same page rather than serving the first one', async () => {
    const { loadGoogleMaps, MapsKeyChangedError } = await fresh();
    void loadGoogleMaps('key-a');
    await expect(loadGoogleMaps('key-b')).rejects.toBeInstanceOf(MapsKeyChangedError);
    expect(scripts()).toHaveLength(1);
  });

  it('after a script that failed to load, removes it and tries afresh, with any key', async () => {
    const { loadGoogleMaps } = await fresh();
    const first = loadGoogleMaps('key-a');
    scripts()[0]?.dispatchEvent(new Event('error'));
    await expect(first).rejects.toThrow('The map could not be loaded.');
    expect(scripts()).toHaveLength(0);
    void loadGoogleMaps('key-b');
    expect(scripts()).toHaveLength(1);
    expect(new URL(scripts()[0]?.src ?? '').searchParams.get('key')).toBe('key-b');
  });

  it("keeps Google's refusal of the key for the page, so a map opened later is told at once", async () => {
    const { loadGoogleMaps, onMapsAuthFailure } = await fresh();
    void loadGoogleMaps('key-a');
    const open = vi.fn();
    const stop = onMapsAuthFailure(open);
    (w.gm_authFailure as () => void)();
    expect(open).toHaveBeenCalledTimes(1);
    stop();
    // The map was closed before (or after) Google refused: opening it again shows the refusal straight away.
    const later = vi.fn();
    onMapsAuthFailure(later);
    expect(later).toHaveBeenCalledTimes(1);
  });
});
