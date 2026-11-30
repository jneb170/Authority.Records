import { vi } from 'vitest';
import { navigateBridge } from './routerBridge';

describe('navigateBridge', () => {
  const setup = () => {
    const router = { navigate: vi.fn() };
    const load = vi.fn();
    return { router, load, go: navigateBridge(router, load) };
  };

  it('gives a path under /app to the router without the prefix', () => {
    const { router, load, go } = setup();
    go('/app/cases/5#filing');
    expect(router.navigate).toHaveBeenCalledWith({ href: '/cases/5#filing' });
    go('/app');
    expect(router.navigate).toHaveBeenLastCalledWith({ href: '/' });
    expect(load).not.toHaveBeenCalled();
  });

  it('loads a classic page outside /app with a full page load', () => {
    const { router, load, go } = setup();
    go('/incidents/10007#nibrs-section');
    expect(load).toHaveBeenCalledWith('/incidents/10007#nibrs-section');
    expect(router.navigate).not.toHaveBeenCalled();
    go('/applications/1');
    expect(load).toHaveBeenLastCalledWith('/applications/1');
  });
});
