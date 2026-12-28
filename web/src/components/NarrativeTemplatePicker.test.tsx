// The "Start from a template" picker (roadmap 2.4): offered only where the owner has offense codes and the reader holds
// picklist.read; a template goes into the box as text, at the cursor, and never replaces what was typed.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createRef } from 'react';
import { vi } from 'vitest';
import type { CurrentUser } from '../auth/session';

const mock = vi.hoisted(() => ({
  offered: vi.fn<(codes: readonly string[]) => Promise<unknown>>(),
}));

vi.mock('../api/narrativeTemplates', () => ({
  narrativeTemplatesForReportQuery: (codes: readonly string[]) => ({
    queryKey: ['narrative-templates', 'for-report', codes],
    queryFn: () => mock.offered(codes),
  }),
}));

const { NarrativeTemplatePicker } = await import('./NarrativeTemplatePicker');

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const hostile = '<img src=x onerror="alert(1)"> [what happened]';

function show(over: { offenseCodes?: readonly string[] | undefined; who?: CurrentUser; content?: string } = {}) {
  const onInsert = vi.fn();
  const box = createRef<HTMLTextAreaElement>();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const has = 'offenseCodes' in over;
  render(
    <QueryClientProvider client={client}>
      <textarea ref={box} aria-label="Narrative" defaultValue={over.content ?? ''} />
      <NarrativeTemplatePicker
        user={over.who ?? user('picklist.read')}
        offenseCodes={has ? over.offenseCodes : ['220']}
        contentRef={box}
        content={over.content ?? ''}
        onInsert={onInsert}
      />
    </QueryClientProvider>,
  );
  return { onInsert, box };
}

beforeEach(() => {
  mock.offered
    .mockReset()
    .mockResolvedValue([
      { id: 't1', name: 'Burglary', offenseCodes: ['220'], text: 'Entry:\n[how]', from: 'Agency', roleName: null },
      { id: 't2', name: '<b>Odd</b>', offenseCodes: [], text: hostile, from: 'Agency', roleName: null },
    ]);
});

describe('the narrative template picker', () => {
  it('is not offered, and asks nothing, for an owner without offense codes or a reader without picklist.read', async () => {
    show({ offenseCodes: undefined });
    show({ who: user('records.read') });
    await new Promise((r) => setTimeout(r, 20));
    expect(screen.queryByText('Insert template')).toBeNull();
    expect(mock.offered).not.toHaveBeenCalled();
  });

  it('asks for the templates of the report’s codes and fills an empty narrative', async () => {
    const u = userEvent.setup();
    const { onInsert } = show();
    await u.click(await screen.findByRole('button', { name: /Start from a template/ }));
    await u.click(await screen.findByRole('option', { name: 'Burglary' }));
    await u.click(screen.getByRole('button', { name: 'Insert template' }));
    expect(mock.offered).toHaveBeenCalledWith(['220']);
    expect(onInsert).toHaveBeenCalledWith('Entry:\n[how]', 'Entry:\n[how]'.length, undefined);
  });

  it('keeps what was typed, inserting after the cursor, and passes markup on as text', async () => {
    const u = userEvent.setup();
    const { onInsert, box } = show({ content: 'Arrived at 0412.' });
    box.current?.setSelectionRange(16, 16);
    await u.click(await screen.findByRole('button', { name: /Start from a template/ }));
    const option = await screen.findByRole('option', { name: '<b>Odd</b>' });
    expect(option.querySelector('b')).toBeNull();
    await u.click(option);
    await u.click(screen.getByRole('button', { name: 'Insert template' }));
    expect(onInsert).toHaveBeenCalledWith(`Arrived at 0412.\n\n${hostile}`, 16 + 2 + hostile.length, undefined);
    expect(document.querySelector('img')).toBeNull();
  });

  it('tells two templates of one name apart by whose they are, and inserts the one chosen', async () => {
    const u = userEvent.setup();
    mock.offered.mockResolvedValue([
      { id: 'u', name: 'Burglary', offenseCodes: [], text: 'Mine', from: 'User', roleName: null },
      { id: 'r', name: 'Burglary', offenseCodes: [], text: 'The role’s', from: 'Role', roleName: 'Patrol officer' },
      { id: 'a', name: 'Burglary', offenseCodes: [], text: 'The agency’s', from: 'Agency', roleName: null },
      { id: 'j', name: 'Burglary', offenseCodes: [], text: 'The region’s', from: 'Region', roleName: null },
    ]);
    const { onInsert } = show();
    await u.click(await screen.findByRole('button', { name: /Start from a template/ }));
    await screen.findByRole('option', { name: 'Burglary (my own)' });
    expect(screen.getAllByRole('option').map((o) => o.textContent)).toEqual([
      'Burglary (my own)',
      'Burglary (Patrol officer)',
      'Burglary',
      'Burglary (from the region)',
    ]);
    await u.click(screen.getByRole('option', { name: 'Burglary (Patrol officer)' }));
    await u.click(screen.getByRole('button', { name: 'Insert template' }));
    expect(onInsert).toHaveBeenCalledWith('The role’s', 'The role’s'.length, undefined);
  });

  it('shows nothing when no template is offered', async () => {
    mock.offered.mockResolvedValue([]);
    show();
    await waitFor(() => expect(mock.offered).toHaveBeenCalled());
    expect(screen.queryByRole('button', { name: 'Insert template' })).toBeNull();
  });

  it('says so when the read fails, and writing goes on', async () => {
    mock.offered.mockRejectedValue(new Error('offline'));
    show();
    expect(await screen.findByText(/Could not load the narrative templates/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Narrative' })).toBeInTheDocument();
  });
});
