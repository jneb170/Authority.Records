// What the form that files a case, or discloses more, says of its files (roadmap 1.8, D26), with the API replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import type { CaseFiling } from './api';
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
  disclosableCount: 5,
  withheldFileCount: 0,
  notSent: [],
} as unknown as CaseFiling;

const mount = (kind: FilingFormKind, over: Partial<CaseFiling> = {}) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FilingForm
        kind={kind}
        caseId="c1"
        detail={caseDetail()}
        data={filings({ filings: [{ ...filing, ...over }] })}
        filing={{ ...filing, ...over }}
        ctx={{ zone: 'America/Chicago', modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } }}
        onCancel={() => undefined}
        onDone={() => undefined}
      />
    </QueryClientProvider>,
  );

const never =
  'other details of the report, the case, the arrests, the citations and the property, such as booking, family violence and offense coding; what is recorded only on the warrants, protection orders, dispatch calls, field contacts, vehicles, people and places of the report, its arrests, its citations and its property, their files and photos included; arrests, citations and property that are not on the report, and arrests and citations of a juvenile other than the defendant, their narratives, files and photos included; anything that a court order closed; physical evidence; digital evidence kept in another system; what was deleted, or removed from a record, and is still held';

describe('the files of a filing', () => {
  it('are counted with the narratives and log entries that go', () => {
    mount('file');
    expect(
      screen.getByText(
        /5 narratives, log entries, files, arrests and citations \(struck entries, and the narratives, files and booking photos of the report's arrests, citations and property, included\)/,
      ),
    ).toBeInTheDocument();
    expect(screen.queryByText(/may name a protected victim/)).not.toBeInTheDocument();
  });

  it.each(['file', 'disclose'] as const)(
    'go along though the user may not see them, and the %s form says whose copy the prosecutor needs',
    (kind) => {
      mount(kind, { withheldFileCount: 2 });
      const said = screen.getByText('2 files on this case may name a protected victim').closest('[role=status]');
      expect(said).toHaveTextContent(
        (kind === 'file'
          ? 'They go to the prosecutor like the rest'
          : 'What the prosecutor has not had goes like the rest') +
          ', and your copy of the packet leaves them out. ' +
          "Somebody who may see protected victims' names must download the packet the prosecutor is given.",
      );
    },
  );

  it.each(['file', 'disclose'] as const)(
    'and what the packet never holds are said on the %s form before the officer certifies',
    (kind) => {
      mount(kind);
      const said = screen.getByText('What the packet does not hold').closest('[role=status]');
      expect(said).toHaveTextContent(
        `O${never.slice(1)}. The cover tells the prosecutor to ask for it, and you do not certify that it was given. If any of it must be disclosed, arrange it with the records office.`,
      );
      expect(
        screen.getByRole('checkbox', {
          name: new RegExp(
            kind === 'file'
              ? `is being given to the prosecutor, except the following, which is not in this packet: ${never}\\.`
              : 'what is sent with this disclosure was discovered, acquired or changed by the agency after filing 1, or was not in an earlier disclosure, and is being given to the prosecutor\\.$',
          ),
        }),
      ).toBeInTheDocument();
    },
  );

  it("on the report's records that stay behind are named in the server's words, and one nobody named stays unnamed", () => {
    mount('file', {
      notSent: [
        '2 files and 1 booking photo of arrest 26-000123',
        'a record that I cannot read, with its narratives and files',
      ],
    });
    const said = screen.getByText('Not everything goes with the packet').closest('[role=status]');
    expect(said).toHaveTextContent(
      `2 files and 1 booking photo of arrest 26-000123; a record that you cannot read, with its narratives and files; ${never}. The cover`,
    );
    expect(
      screen.getByRole('checkbox', {
        name: new RegExp(
          `${never}; 2 files and 1 booking photo of arrest 26-000123; a record that I cannot read, with its narratives and files\\.`,
        ),
      }),
    ).toBeInTheDocument();
  });

  it('are not spoken of where nothing is sent', () => {
    mount('caseNumber', { withheldFileCount: 2, notSent: ['1 file of arrest 26-000123'] });
    expect(screen.queryByText(/may name a protected victim|26-000123|does not hold/)).not.toBeInTheDocument();
  });
});
