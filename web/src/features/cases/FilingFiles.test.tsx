// What the form that files a case, or discloses more, says of its files (roadmap 1.8, D26), with the API replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import type { CaseFiling, CaseFilings } from './api';
import type { FilingFormKind } from './FilingForms';
import { caseDetail, filings } from './fixtures';

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));

const { FilingForm } = await import('./FilingForms');

const filing = {
  id: 'f1',
  number: 1,
  status: 'Draft',
  prosecutorOffice: 'County Attorney',
  prosecutorCaseNumber: null,
  charges: [],
  checklist: [],
  disclosures: [],
  undisclosed: [{ itemType: 'Attachment', itemId: 'a1', label: 'File INC-A1: Front door' }],
} as unknown as CaseFiling;

const mount = (kind: FilingFormKind, data: Partial<CaseFilings>) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FilingForm
        kind={kind}
        caseId="c1"
        detail={caseDetail()}
        data={filings({ filings: [filing], ...data })}
        filing={filing}
        ctx={{ zone: 'America/Chicago', modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } }}
        onCancel={() => undefined}
        onDone={() => undefined}
      />
    </QueryClientProvider>,
  );

describe('the files of a filing', () => {
  it('are counted with the narratives and log entries that go', () => {
    mount('file', { disclosableCount: 5 });
    expect(screen.getByText(/5 narratives, log entries and files \(struck entries included\)/)).toBeInTheDocument();
    expect(screen.queryByText(/may name a protected victim/)).not.toBeInTheDocument();
  });

  it.each(['file', 'disclose'] as const)(
    'go along though the user may not see them, and the %s form says whose copy the prosecutor needs',
    (kind) => {
      mount(kind, { disclosableCount: 5, withheldFileCount: 2 });
      const said = screen.getByText('2 files on this case may name a protected victim').closest('[role=status]');
      expect(said).toHaveTextContent(
        'They go to the prosecutor like the rest, and your copy of the packet leaves them out. ' +
          "Somebody who may see protected victims' names must download the packet the prosecutor is given.",
      );
    },
  );

  it('are not spoken of where nothing is sent', () => {
    mount('caseNumber', { withheldFileCount: 2 });
    expect(screen.queryByText(/may name a protected victim/)).not.toBeInTheDocument();
  });
});
