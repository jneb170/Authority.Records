import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Button as AriaButton, Dialog, DialogTrigger, Heading, Modal } from 'react-aria-components';
import { axe } from 'vitest-axe';
import { AppFrame } from '../layout/AppFrame';
import { ModalOverlay } from '../layout/actionSlot';
import { StickyActions } from './StickyActions';

const slot = () => document.getElementById('main-actions') as HTMLElement;

function Editor() {
  return (
    <>
      <form id="editor" aria-label="Editor">
        <label>
          Name
          <input />
        </label>
      </form>
      <StickyActions>
        <button type="submit" form="editor">
          Save
        </button>
      </StickyActions>
    </>
  );
}

describe('StickyActions', () => {
  it('renders in the frame’s action slot, the last child of main, after the form', () => {
    render(
      <AppFrame nav={null} header={null}>
        <Editor />
      </AppFrame>,
    );
    const save = screen.getByRole('button', { name: 'Save' });
    expect(slot()).toContainElement(save);
    expect(screen.getByRole('main').lastElementChild).toBe(slot());
    const form = screen.getByRole('form', { name: 'Editor' });
    expect(form.compareDocumentPosition(save) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('leaves the slot empty when nothing renders into it', async () => {
    const { container } = render(
      <AppFrame nav={null} header={null}>
        <p>Nothing to save here.</p>
      </AppFrame>,
    );
    expect(slot().querySelectorAll(':scope > * > *')).toHaveLength(0);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('renders in place where there is no frame', () => {
    const { container } = render(<Editor />);
    expect(document.getElementById('main-actions')).toBeNull();
    expect(container).toContainElement(screen.getByRole('button', { name: 'Save' }));
  });

  it('renders in place inside a dialog opened from a screen in the frame', async () => {
    function Screen() {
      const [open, setOpen] = useState(false);
      return (
        <DialogTrigger isOpen={open} onOpenChange={setOpen}>
          <AriaButton>Open</AriaButton>
          <ModalOverlay>
            <Modal>
              <Dialog>
                <Heading slot="title">Add a person</Heading>
                <StickyActions>
                  <button type="button">Add</button>
                </StickyActions>
              </Dialog>
            </Modal>
          </ModalOverlay>
        </DialogTrigger>
      );
    }
    render(
      <AppFrame nav={null} header={null}>
        <Screen />
      </AppFrame>,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    const add = await screen.findByRole('button', { name: 'Add' });
    expect(screen.getByRole('dialog', { name: 'Add a person' })).toContainElement(add);
    expect(slot().querySelectorAll(':scope > * > *')).toHaveLength(0);
  });
});

describe('nothing stuck hides the focus (R6)', () => {
  const box = (top: number, bottom: number) => ({ top, bottom, left: 0, right: 100, width: 100, height: bottom - top });

  it('scrolls a field focused under the slot or the header clear of it, and leaves one in the slot alone', () => {
    render(
      <AppFrame nav={null} header={<span>Agency</span>}>
        <Editor />
      </AppFrame>,
    );
    const field = screen.getByRole('textbox', { name: 'Name' });
    const save = screen.getByRole('button', { name: 'Save' });
    Object.defineProperty(slot(), 'offsetHeight', { configurable: true, value: 60 });
    vi.spyOn(slot(), 'getBoundingClientRect').mockReturnValue(box(700, 760) as DOMRect);
    vi.spyOn(screen.getByRole('banner'), 'getBoundingClientRect').mockReturnValue(box(0, 56) as DOMRect);
    const scrolled = vi.fn();
    field.scrollIntoView = scrolled;
    save.scrollIntoView = scrolled;
    const at = vi.spyOn(field, 'getBoundingClientRect');

    at.mockReturnValue(box(680, 720) as DOMRect); // its lower half under the bar
    field.focus();
    expect(scrolled).toHaveBeenCalledWith({ block: 'nearest' });

    field.blur();
    scrolled.mockClear();
    at.mockReturnValue(box(40, 80) as DOMRect); // its upper part under the header
    field.focus();
    expect(scrolled).toHaveBeenCalledTimes(1);

    field.blur();
    scrolled.mockClear();
    at.mockReturnValue(box(300, 340) as DOMRect); // clear of both
    field.focus();
    save.focus(); // in the slot itself
    expect(scrolled).not.toHaveBeenCalled();
  });
});
