import { afterEach, expect, it } from 'vitest';
import { focusIfLostByNow } from './focusAfterDialog';

function control(name: string, parent: Element = document.body) {
  const button = document.createElement('button');
  button.textContent = name;
  parent.append(button);
  return button;
}
const frames = async (count: number) => {
  for (let i = 0; i < count; i++) await new Promise((resolve) => requestAnimationFrame(resolve));
};

afterEach(() => document.body.replaceChildren());

it('moves the focus once the control that had it has gone', async () => {
  const target = control('Release');
  const pressed = control('Modify');
  pressed.focus();
  pressed.remove();
  focusIfLostByNow(() => target);
  await frames(6);
  expect(document.activeElement).toBe(target);
});

it('waits for the dialog that had it to close', async () => {
  const target = control('Release');
  const dialog = document.createElement('div');
  dialog.setAttribute('role', 'dialog');
  document.body.append(dialog);
  control('Change the report', dialog).focus();
  focusIfLostByNow(() => target);
  await frames(6);
  expect(document.activeElement?.textContent).toBe('Change the report');
  dialog.remove();
  await frames(6);
  expect(document.activeElement).toBe(target);
});

it('leaves the focus where the person has put it, also when they lose it a moment later', async () => {
  const target = control('Release');
  const menu = control('Sections');
  menu.focus();
  focusIfLostByNow(() => target);
  await frames(6);
  menu.blur();
  await frames(6);
  expect(document.activeElement).toBe(document.body);
});
