import { describe, expect, it } from 'vitest';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

// The screen's rules are in chooser.ts and tested there. This holds what the screen itself must keep: a type is never a
// wall (E2, E7), so the blank report is reachable from every state of the page that can show a link.
const source = readFileSync(join(__dirname, 'WhatHappenedScreen.tsx'), 'utf8');

describe('WhatHappenedScreen', () => {
  it('offers the blank report beside the list and where the list could not be read', () => {
    expect(source.match(/Start with a blank report/g)).toHaveLength(2);
  });

  it('opens the blank report directly when every type is off', () => {
    expect(source).toContain('if (types.length === 0) return <Navigate to="/incidents/new"');
  });

  it('carries the call into whichever start is chosen', () => {
    expect(source.match(/to="\/incidents\/new" search=\{search\}/g)?.length).toBeGreaterThanOrEqual(3);
  });
});
