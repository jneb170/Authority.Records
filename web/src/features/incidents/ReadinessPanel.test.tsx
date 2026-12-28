// The incident readiness list on the shared checklist (roadmap 2.6) with the API replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';

let answer: { missing: string[]; missingText: string; isComplete: boolean } | Error;

vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentReadinessQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'readiness'],
    queryFn: () => (answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer)),
    retry: false,
  }),
}));

const { ReadinessPanel } = await import('./ReadinessPanel');

const targets = {
  OccurredOn: ['occurred-on'],
  Location: ['location-search', 'sec-location'],
  Description: ['description'],
  Narrative: ['narrative-title'],
  Charge: ['charge-search'],
  FamilyViolence: ['violence-answer'],
};

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ReadinessPanel incidentId="i1" next="open this report" targets={targets} />
      <input id="occurred-on" aria-label="Occurred" />
      <h2 id="sec-location" tabIndex={-1}>
        Location
      </h2>
    </QueryClientProvider>,
  );
}

describe('the incident readiness list', () => {
  it('names the step, lists what is missing and links each item to its field', async () => {
    answer = { missing: ['OccurredOn', 'Location'], missingText: '', isComplete: false };
    mount();
    expect(await screen.findByRole('region', { name: 'Before you open this report, add:' })).toBeInTheDocument();
    expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      'the occurred date and time',
      'a location',
    ]);
    await userEvent.click(screen.getByRole('link', { name: 'the occurred date and time' }));
    expect(screen.getByLabelText('Occurred')).toHaveFocus();
    await userEvent.click(screen.getByRole('link', { name: 'a location' }));
    expect(document.getElementById('sec-location')).toHaveFocus();
  });

  it('says the report is ready when nothing is missing', async () => {
    answer = { missing: [], missingText: '', isComplete: true };
    mount();
    expect(await screen.findByRole('status')).toHaveTextContent('Ready to open this report');
  });

  it('shows nothing when the server cannot answer', async () => {
    answer = new Error('down');
    mount();
    await screen.findByLabelText('Occurred');
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });
});
