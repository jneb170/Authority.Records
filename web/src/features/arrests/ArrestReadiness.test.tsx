// The arrest's completeness checklist (roadmap 2.6) with the API replaced: the server's answer, in the page's words,
// each item a link to the field that supplies it.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

let answer: { missing: string[]; missingText: string; isComplete: boolean } | Error;

vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestReadinessQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'readiness'],
    queryFn: () => (answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer)),
    retry: false,
  }),
}));

const { ArrestReadiness } = await import('./ArrestReadiness');

const targets = {
  Arrestee: ['arrest-arrestee-search', 'arrest-sec-details'],
  ArrestDate: ['arrested-at', 'arrest-sec-details'],
  ArrestType: ['arrest-type', 'arrest-sec-details'],
  Finalized: ['arrest-sec-actions'],
};

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ArrestReadiness arrestId="a1" targets={targets} />
      <h2 id="arrest-sec-details" tabIndex={-1}>
        Details
      </h2>
      <input id="arrest-type" aria-label="Arrest type" />
      <h2 id="arrest-sec-actions" tabIndex={-1}>
        Actions
      </h2>
    </QueryClientProvider>,
  );
}

describe('the arrest completeness checklist', () => {
  it('lists what the server says is missing and links each item to its field; passes axe', async () => {
    answer = { missing: ['Arrestee', 'ArrestType', 'Finalized'], missingText: '', isComplete: false };
    const { container } = mount();

    expect(await screen.findByRole('region', { name: 'Before this arrest is complete, add:' })).toBeInTheDocument();
    expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      'a linked name',
      'an arrest type',
      'to mark the arrest final',
    ]);
    // The arrestee search is not on the page (not editing): the card heading takes the focus.
    await userEvent.click(screen.getByRole('link', { name: 'a linked name' }));
    expect(document.getElementById('arrest-sec-details')).toHaveFocus();
    await userEvent.click(screen.getByRole('link', { name: 'an arrest type' }));
    expect(screen.getByLabelText('Arrest type')).toHaveFocus();
    await userEvent.click(screen.getByRole('link', { name: 'to mark the arrest final' }));
    expect(document.getElementById('arrest-sec-actions')).toHaveFocus();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says the arrest is complete when nothing is missing', async () => {
    answer = { missing: [], missingText: '', isComplete: true };
    mount();
    expect(await screen.findByRole('status')).toHaveTextContent('Complete: everything the arrest needs');
  });

  it('shows nothing when the server cannot answer', async () => {
    answer = new Error('down');
    mount();
    await screen.findByLabelText('Arrest type');
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });
});
