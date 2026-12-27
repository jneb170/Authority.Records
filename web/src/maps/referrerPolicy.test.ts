import { describe, expect, it } from 'vitest';
import html from '../../index.html?raw';

describe('the referrer policy of the app', () => {
  // With "same-origin" Google gets no address from the map's requests, and refuses a key limited to the site.
  it('sends other sites the address of the site and no path', () => {
    expect(html).toContain('<meta name="referrer" content="strict-origin-when-cross-origin" />');
  });
});
