import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { AppFrame } from '../layout/AppFrame';
import { sectionsOnScreen, withErrors, type ScreenSection } from '../layout/screenSections';
import { SectionNav } from './SectionNav';
import { StickyActions } from './StickyActions';

const slot = () => document.getElementById('main-actions') as HTMLElement;

function Card({ id, title }: { id: string; title: string }) {
  return (
    <section aria-labelledby={id}>
      <h2 id={id} tabIndex={-1}>
        {title}
      </h2>
    </section>
  );
}

// Declared out of the page's order, with one the page does not show.
const declared: ScreenSection[] = [
  { id: 'people', label: 'People' },
  { id: 'sealed', label: 'Sealed' },
  { id: 'numbers', label: 'Numbers', errors: 1 },
  { id: 'when', label: 'When', errors: 2 },
];

function Record({ sections = declared }: { sections?: ScreenSection[] }) {
  return (
    <>
      <h1>Report</h1>
      <Card id="numbers" title="Numbers" />
      <Card id="when" title="When" />
      <Card id="people" title="People" />
      <StickyActions>
        <button type="button">Save</button>
      </StickyActions>
      <SectionNav sections={sections} />
    </>
  );
}

const inFrame = (
  <AppFrame nav={null} header={null}>
    <Record />
  </AppFrame>
);

const openMenu = async () => {
  await userEvent.click(screen.getByRole('button', { name: 'Sections' }));
  return screen.findByRole('menu', { name: 'Sections' });
};
/** Where each heading stands in the viewport (768 px high in jsdom: a quarter is 192). */
const headingsAt = (tops: Record<string, number>) => {
  for (const [id, top] of Object.entries(tops))
    vi.spyOn(document.getElementById(id) as HTMLElement, 'getBoundingClientRect').mockReturnValue({ top } as DOMRect);
};

describe('SectionNav', () => {
  it('puts its button at the start of the bar, before the actions, whichever rendered first', () => {
    render(inFrame);
    const button = screen.getByRole('button', { name: 'Sections' });
    const save = screen.getByRole('button', { name: 'Save' });
    expect(slot()).toContainElement(button);
    expect(button.compareDocumentPosition(save) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('lists the sections on the page in the page’s order, with their errors', async () => {
    render(inFrame);
    const menu = await openMenu();
    const items = within(menu).getAllByRole('menuitem');
    expect(items.map((i) => i.textContent)).toEqual(['Numbers1 field to fix', 'When2 fields to fix', 'People']);
    expect((await axe(document.body)).violations).toEqual([]);
  });

  it('focuses the heading of the section chosen, scrolls to its card, and marks it when opened again', async () => {
    render(inFrame);
    const card = screen.getByRole('region', { name: 'People' });
    card.scrollIntoView = vi.fn();
    await openMenu();
    await userEvent.click(screen.getByRole('menuitem', { name: 'People' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'People' })).toHaveFocus());
    expect(card.scrollIntoView).toHaveBeenCalledWith({ block: 'start' });
    expect(screen.queryByRole('menu')).toBeNull();

    await openMenu();
    expect(screen.getByRole('menuitem', { name: 'People' })).toHaveAttribute('aria-current', 'location');
  });

  it('marks the section in view: the lowest whose heading passed the top of the screen', async () => {
    render(inFrame);
    window.scrollY = 900; // scrolled since any jump
    // The last beside the first, as a side column's card stands.
    headingsAt({ numbers: -400, when: 100, people: -400 });
    const menu = await openMenu();
    const current = within(menu)
      .getAllByRole('menuitem')
      .filter((i) => i.hasAttribute('aria-current'));
    expect(current.map((i) => i.textContent)).toEqual(['When2 fields to fix']);
    window.scrollY = 0;
  });

  it('renders in place without a frame, and its sections go with the screen', () => {
    const { rerender, unmount } = render(<Record />);
    expect(screen.getByRole('button', { name: 'Sections' })).toBeVisible();
    expect(sectionsOnScreen().map((s) => s.id)).toEqual(['numbers', 'when', 'people']);
    rerender(<Record sections={[{ id: 'when', label: 'When' }]} />);
    expect(sectionsOnScreen()).toEqual([{ id: 'when', label: 'When' }]);
    act(() => unmount());
    expect(sectionsOnScreen()).toEqual([]);
  });
});

describe('withErrors', () => {
  it('counts the fields in error in each section', () => {
    const sections = [
      { id: 'when', label: 'When', fields: ['from', 'to'] as const },
      { id: 'people', label: 'People' },
    ];
    expect(withErrors<'from' | 'to'>(sections, { from: { message: 'Enter a date.' }, to: undefined })).toEqual([
      { id: 'when', label: 'When', errors: 1 },
      { id: 'people', label: 'People', errors: 0 },
    ]);
  });
});
