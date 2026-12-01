import { afterEach, describe, expect, it } from 'vitest';
import { focusWhenPresent } from './focusAfterDialog';

const frame = () => new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));

describe('focusWhenPresent', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('focuses an element that is rendered only after the first frame', async () => {
    focusWhenPresent(() => document.getElementById('late'));
    // The first frame finds nothing: the element is committed after it, as a slow React commit would.
    document.body.innerHTML = '<div id="late" tabindex="-1"></div>';
    await frame();
    await frame();
    expect(document.getElementById('late')).toHaveFocus();
  });

  it('gives up once the frames are used, and does not throw', async () => {
    focusWhenPresent(() => document.getElementById('never'), 2);
    await frame();
    await frame();
    await frame();
    expect(document.body).toHaveFocus();
  });
});
