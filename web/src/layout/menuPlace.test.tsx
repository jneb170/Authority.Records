import { render, screen } from '@testing-library/react';
import { useMenuAtCurrentEntry } from './menuPlace';

function Menu({ shown = true }: { shown?: boolean }) {
  const menu = useMenuAtCurrentEntry(shown);
  return (
    <div ref={menu} data-testid="menu">
      <a href="/app/">Home</a>
      <a href="/app/admin/roles" aria-current="page">
        Roles
      </a>
    </div>
  );
}

/** jsdom lays nothing out: the menu is 600 high at the top of the window, and the page's entry 40 high at `top`. */
function layOut(top: number) {
  vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function (this: Element) {
    return this.getAttribute('aria-current') === 'page' ? new DOMRect(0, top, 200, 40) : new DOMRect(0, 0, 200, 600);
  });
}

afterEach(() => vi.restoreAllMocks());

it("starts with the page's entry in the middle when it would be out of view", () => {
  layOut(1000);
  render(<Menu />);
  expect(screen.getByTestId('menu').scrollTop).toBe(720);
});

it('starts at the top when the entry is in view there', () => {
  layOut(500);
  render(<Menu />);
  expect(screen.getByTestId('menu').scrollTop).toBe(0);
});

it('leaves a menu that is not shown alone', () => {
  layOut(1000);
  render(<Menu shown={false} />);
  expect(screen.getByTestId('menu').scrollTop).toBe(0);
});
