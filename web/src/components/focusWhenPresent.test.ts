import { afterEach, describe, expect, it } from 'vitest';
import { focusWhenPresent } from './focusAfterDialog';

const frame = () => new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
const render = (id: string) => {
  document.body.innerHTML = `<div id="${id}" tabindex="-1"></div>`;
};

describe('focusWhenPresent', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('focuses an element that is rendered only after the first frame', async () => {
    focusWhenPresent(() => document.getElementById('late'));
    // The first frame finds nothing, as when it fires before React has committed the message.
    await frame();
    expect(document.body).toHaveFocus();
    render('late');
    await frame();
    await frame();
    expect(document.getElementById('late')).toHaveFocus();
  });

  it('gives up once its frames are used, and does not throw', async () => {
    focusWhenPresent(() => document.getElementById('never'), 2);
    await frame();
    await frame();
    await frame();
    render('never');
    await frame();
    await frame();
    expect(document.getElementById('never')).not.toHaveFocus();
  });
});
