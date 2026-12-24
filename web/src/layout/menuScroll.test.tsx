import { useRef } from 'react';
import { render, screen } from '@testing-library/react';
import { menuScrollKey, useKeptMenuScroll } from './menuScroll';

function Menu() {
  const menu = useRef<HTMLDivElement>(null);
  useKeptMenuScroll(menu, true);
  return <div ref={menu} data-testid="menu" />;
}

afterEach(() => window.sessionStorage.clear());

it('starts where the last page left the menu, and keeps where this one leaves it', () => {
  window.sessionStorage.setItem(menuScrollKey, '420');
  render(<Menu />);
  const menu = screen.getByTestId('menu');
  expect(menu.scrollTop).toBe(420);

  menu.scrollTop = 80;
  window.dispatchEvent(new Event('pagehide'));
  expect(window.sessionStorage.getItem(menuScrollKey)).toBe('80');
});

it('starts at the top when nothing usable was kept', () => {
  window.sessionStorage.setItem(menuScrollKey, 'soon');
  render(<Menu />);
  expect(screen.getByTestId('menu').scrollTop).toBe(0);
});
