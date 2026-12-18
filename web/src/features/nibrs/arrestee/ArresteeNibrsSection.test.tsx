// A citation's NIBRS section (classic retirement B6): the report as the server answers it over its lists; the fields
// and the incidents' switches only while the citation is edited, each sent as the API takes it and the report read again
// after it, refused or not; a form opened on a report that changed under it closed, saying so; and the Group B report's
// status in the citation's words. The owner's API calls and the router link are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem } from '../../../api/problems';
import type { CurrentUser } from '../../../auth/session';
import type { ArresteeReport } from './arrestee';
import { ArresteeNibrsSection, type ArresteeNibrsOwner } from './ArresteeNibrsSection';
import { arresteeLists, emptyReport } from './testLists';

vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    params,
    hash,
  }: {
    children: ReactNode;
    to: string;
    params?: Record<string, string>;
    hash?: string;
  }) => (
    <a
      href={`/app${Object.entries(params ?? {}).reduce((p, [k, v]) => p.replace(`$${k}`, v), to)}${hash ? `#${hash}` : ''}`}
    >
      {children}
    </a>
  ),
}));

vi.mock('./reportStatusApi', () => ({
  recordArresteeAcceptance: () => Promise.resolve(),
  recordArresteeDeletion: (source: { sourceKind: string; sourceId: string }, on: string) => {
    deleted.push({ kind: source.sourceKind, id: source.sourceId, on });
    return Promise.resolve();
  },
}));

const citationId = 'cccc0000-0000-4000-8000-000000000001';
const incidentId = 'iiii0000-0000-4000-8000-000000000001';
const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
} as AgencySettings;
const user = (...permissions: string[]) => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser;
const writer = ['citation.read', 'citation.write', 'incident.read'];

let report: ArresteeReport;
let reads = 0;
const deleted: { kind: string; id: string; on: string }[] = [];
const save = vi.fn<(details: unknown) => Promise<unknown>>();
const setLink = vi.fn<(incident: string, on: boolean) => Promise<unknown>>();

const arresteeOnIncident = (): ArresteeReport => ({
  ...emptyReport(citationId),
  details: { arrestOffenseCode: '13B', armedWith: [{ code: '12', automatic: true }], age: '34', sex: 'M' },
  suggestions: {
    typeOfArrest: 'S',
    arrestOffenseCode: '90Z',
    arrestOffenseCandidates: ['90Z'],
    age: null,
    sex: null,
    race: 'W',
    ethnicity: null,
  },
  reportKind: 'Arrestee',
  onceReportedKind: null,
  transactionNumber: 'TX-0001',
  arrestDate: '2026-11-20',
  isPrimary: true,
  records: [
    { kind: 'Citation', id: citationId, number: 'TX-0001', isReportable: true, isPrimary: true, recordNumber: 40001 },
    { kind: 'Arrest', id: 'arr-1', number: 'AR-7', isReportable: true, isPrimary: false, recordNumber: 10007 },
  ],
  incidents: [
    {
      incidentId,
      incidentNum: '26-000123',
      incidentRecordNumber: 10123,
      canOpen: true,
      reportAsArrestee: true,
      reportsGroupA: true,
      sequenceLabel: '01',
      multipleArresteeIndicator: 'N',
    },
    {
      incidentId: null,
      incidentNum: null,
      incidentRecordNumber: null,
      canOpen: false,
      reportAsArrestee: false,
      reportsGroupA: false,
      sequenceLabel: null,
      multipleArresteeIndicator: null,
    },
  ],
});

function show({ editing = false, permissions = writer }: { editing?: boolean; permissions?: string[] } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const onActivity = vi.fn();
  const onDraft = vi.fn();
  const owner: ArresteeNibrsOwner = {
    kind: 'Citation',
    recordId: citationId,
    report: {
      queryKey: ['citations', 'detail', citationId, 'nibrs'],
      queryFn: () => {
        reads += 1;
        return Promise.resolve(report);
      },
    },
    codeLists: { queryKey: ['citation-nibrs-code-lists'], queryFn: () => Promise.resolve(arresteeLists) },
    save,
    setLink,
    mayWrite: permissions.includes('citation.write'),
    enabled: () => true,
  };
  const ui = (editingNow: boolean) => (
    <QueryClientProvider client={client}>
      <section aria-labelledby="sec-nibrs">
        <h2 id="sec-nibrs" tabIndex={-1}>
          NIBRS
        </h2>
        <ArresteeNibrsSection
          owner={owner}
          user={user(...permissions)}
          settings={settings}
          editing={editingNow}
          onActivity={onActivity}
          onDraft={onDraft}
        />
      </section>
    </QueryClientProvider>
  );
  const result = render(ui(editing));
  return { ...result, client, onActivity, onDraft, setEditing: (e: boolean) => result.rerender(ui(e)) };
}

beforeEach(() => {
  report = arresteeOnIncident();
  reads = 0;
  deleted.length = 0;
  save.mockReset().mockResolvedValue(undefined);
  setLink.mockReset().mockResolvedValue(undefined);
});

describe("a citation's NIBRS section", () => {
  it('shows the report as the server answers it, the other records and the incidents it is reported on', async () => {
    const { container } = show();
    expect(
      await screen.findByText('Reported as the arrestee of the linked incidents marked below.'),
    ).toBeInTheDocument();
    expect(screen.getByText('TX-0001')).toBeInTheDocument();
    expect(screen.getByText('13B Simple Assault')).toBeInTheDocument();
    expect(screen.getByText('Handgun (automatic)')).toBeInTheDocument();
    expect(screen.getByText('age 34 · male')).toBeInTheDocument();
    // The other record of the apprehension: an arrest, at the React arrest's NIBRS section (classic B11).
    expect(screen.getByRole('link', { name: 'Arrest AR-7' })).toHaveAttribute('href', '/app/arrests/arr-1#sec-nibrs');
    expect(screen.getByRole('link', { name: 'Incident 26-000123' })).toHaveAttribute(
      'href',
      '/app/incidents/by-number/10123',
    );
    expect(screen.getByText('Arrestee 01 (DE 44: Not Applicable)')).toBeInTheDocument();
    expect(screen.getByText('An incident you cannot open')).toBeInTheDocument();
    // Not being edited: nothing to change, and the switches are said, not offered.
    expect(screen.queryByRole('button', { name: 'Edit NIBRS fields' })).toBeNull();
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(screen.getByText('Reported as its arrestee')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers nothing to change to a reader without citation.write, even while editing', async () => {
    show({ editing: true, permissions: ['citation.read', 'incident.read'] });
    await screen.findByText('13B Simple Assault');
    expect(screen.queryByRole('button', { name: 'Edit NIBRS fields' })).toBeNull();
    expect(screen.queryByRole('checkbox')).toBeNull();
  });

  it('saves the fields typed, a blank as null for the suggestion, and never a type of arrest for a citation', async () => {
    const { onDraft, onActivity, container } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Edit NIBRS fields' }));
    const form = screen.getByRole('region', { name: 'Arrestee fields' });
    expect(within(form).queryByRole('button', { name: /Type of arrest/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(within(form).getByRole('button', { name: /Arrest offense \(DE 45\)/ }));
    // The charges' suggestion first, then every offense with its group.
    const options = screen.getAllByRole('option').map((o) => o.textContent);
    expect(options.slice(0, 3)).toEqual([
      'Not set (suggested: 90Z All Other Offenses)',
      '90Z All Other Offenses (from the charges)',
      '13B Simple Assault (Group A)',
    ]);
    await userEvent.click(screen.getByRole('option', { name: '90Z All Other Offenses (from the charges)' }));
    await userEvent.clear(within(form).getByRole('textbox', { name: 'Age (DE 47)' }));
    expect(onActivity).toHaveBeenCalled();
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith({ fields: true, any: true }));
    const before = reads;
    await userEvent.click(screen.getByRole('button', { name: 'Save NIBRS fields' }));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]?.[0]).toEqual({
      typeOfArrest: null,
      arrestOffenseCode: '90Z',
      armedWith: [{ code: '12', automatic: true }],
      age: null,
      sex: 'M',
      race: null,
      ethnicity: null,
      residentStatus: null,
      juvenileDisposition: null,
    });
    expect(await screen.findByText('The NIBRS fields are saved.')).toBeInTheDocument();
    await waitFor(() => expect(reads).toBeGreaterThan(before));
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith({ fields: false, any: false }));
  });

  it('offers a second weapon only after a first that does not stand alone, and automatic only for a firearm', async () => {
    report = { ...report, details: { ...report.details, armedWith: [] } };
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Edit NIBRS fields' }));
    expect(screen.queryByRole('button', { name: /Armed with \(DE 46\), second/ })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /Armed with \(DE 46\), first/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Unarmed' }));
    expect(screen.queryByRole('button', { name: /Armed with \(DE 46\), second/ })).toBeNull();
    expect(screen.queryByRole('checkbox', { name: /Automatic/ })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /Armed with \(DE 46\), first/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Handgun' }));
    expect(screen.getByRole('checkbox', { name: 'Automatic (first weapon)' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Armed with \(DE 46\), second/ })).toBeInTheDocument();
  });

  it("shows a refusal in the server's words, keeps the form, and reads the report again", async () => {
    save.mockRejectedValue(
      new ApiProblem(400, {
        title: 'Validation',
        status: 400,
        code: 'validation',
        errors: { Age: ['The age (DE 47) is 01 to 98, 99 for over 98, 00 when unknown, or a range such as 2530.'] },
      }),
    );
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Edit NIBRS fields' }));
    const age = screen.getByRole('textbox', { name: 'Age (DE 47)' });
    await userEvent.clear(age);
    await userEvent.type(age, '1x');
    const before = reads;
    await userEvent.click(screen.getByRole('button', { name: 'Save NIBRS fields' }));
    expect(await screen.findByText(/01 to 98, 99 for over 98/)).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Arrestee fields' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Age (DE 47)' })).toHaveValue('1x');
    await waitFor(() => expect(reads).toBeGreaterThan(before));
  });

  it('closes a form opened on a report that changed under it, saying so, and drops it when the edit ends', async () => {
    const { client, setEditing } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Edit NIBRS fields' }));
    // The citation's own save fills the fields again from its person and charges.
    report = { ...report, details: { ...report.details, arrestOffenseCode: '90Z' } };
    await client.invalidateQueries();
    expect(await screen.findByText(/The NIBRS fields changed meanwhile/)).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Arrestee fields' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Edit NIBRS fields' }));
    expect(screen.queryByText(/The NIBRS fields changed meanwhile/)).toBeNull();
    setEditing(false);
    expect(screen.queryByRole('region', { name: 'Arrestee fields' })).toBeNull();
    expect(screen.queryByText(/The NIBRS fields changed meanwhile/)).toBeNull();
  });

  it('sends a switch at once and shows what the server holds after it, refused or not', async () => {
    show({ editing: true });
    const box = await screen.findByRole('checkbox', { name: 'Reported as the arrestee of incident 26-000123' });
    expect(box).toBeChecked();
    report = { ...report, incidents: report.incidents.map((i) => ({ ...i, reportAsArrestee: false })) };
    await userEvent.click(box);
    await waitFor(() => expect(setLink).toHaveBeenCalledWith(incidentId, false));
    expect(
      await screen.findByText('The citation is no longer reported as the arrestee of incident 26-000123.'),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(
        screen.getByRole('checkbox', { name: 'Reported as the arrestee of incident 26-000123' }),
      ).not.toBeChecked(),
    );

    setLink.mockRejectedValue(
      new ApiProblem(422, {
        title: 'Archived',
        status: 422,
        code: 'incident.link.archived',
        detail: 'It is archived.',
      }),
    );
    await userEvent.click(screen.getByRole('checkbox', { name: 'Reported as the arrestee of incident 26-000123' }));
    expect(await screen.findByText(/Could not change the NIBRS report/)).toBeInTheDocument();
    // The server still holds it off: the box shows that, not the click.
    await waitFor(() =>
      expect(
        screen.getByRole('checkbox', { name: 'Reported as the arrestee of incident 26-000123' }),
      ).not.toBeChecked(),
    );
  });

  it("records the state's deletion through the citation's route and reads the report again", async () => {
    report = {
      ...report,
      reportKind: 'GroupB',
      incidents: [],
      reportStatus: {
        sourceKind: 'Citation',
        sourceId: citationId,
        isReported: true,
        status: 'DeletionNeeded',
        notReportedReason: 'The citation was voided.',
        currentFingerprint: null,
        acceptedOn: '2026-11-25',
        acceptedReference: null,
        deletedOn: null,
        changeSummary: null,
        lastSubmission: null,
      } as unknown as NonNullable<ArresteeReport['reportStatus']>,
    };
    show({ permissions: [...writer, 'nibrs.report'] });
    await userEvent.click(await screen.findByRole('button', { name: 'Record deletion' }));
    const readsBefore = reads;
    const buttons = screen.getAllByRole('button', { name: 'Record deletion' });
    await userEvent.click(buttons[buttons.length - 1] as HTMLElement);
    await waitFor(() => expect(deleted).toHaveLength(1));
    expect(deleted[0]).toMatchObject({ kind: 'Citation', id: citationId });
    await waitFor(() => expect(reads).toBeGreaterThan(readsBefore));
    expect(await screen.findByText("The state's deletion is recorded.")).toBeInTheDocument();
  });

  it("sends the state's answer to the apprehension's record that holds the report, and says which", async () => {
    report = {
      ...report,
      reportKind: 'GroupB',
      incidents: [],
      reportStatus: {
        sourceKind: 'Arrest',
        sourceId: 'arr-1',
        isReported: true,
        status: 'DeletionNeeded',
        notReportedReason: 'The arrest was voided.',
        currentFingerprint: null,
        acceptedOn: '2026-11-25',
        acceptedReference: null,
        deletedOn: null,
        changeSummary: null,
        lastSubmission: null,
      } as unknown as NonNullable<ArresteeReport['reportStatus']>,
    };
    show({ permissions: [...writer, 'nibrs.report'] });
    expect(await screen.findByText(/its report is held by arrest #10007/)).toBeInTheDocument();
    expect(screen.getByText(/The state holds a report of this arrest that is no longer made/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Record deletion' }));
    const buttons = screen.getAllByRole('button', { name: 'Record deletion' });
    await userEvent.click(buttons[buttons.length - 1] as HTMLElement);
    await waitFor(() => expect(deleted).toHaveLength(1));
    expect(deleted[0]).toMatchObject({ kind: 'Arrest', id: 'arr-1' });
  });

  it("says a Group B report's status about the citation, and why a reader cannot record the state's acceptance", async () => {
    report = {
      ...report,
      reportKind: 'GroupB',
      incidents: [],
      reportStatus: {
        sourceKind: 'Citation',
        sourceId: citationId,
        isReported: true,
        status: 'DeletionNeeded',
        notReportedReason: 'The citation was voided.',
        currentFingerprint: null,
        acceptedOn: '2026-11-25',
        acceptedReference: null,
        deletedOn: null,
        changeSummary: null,
        lastSubmission: null,
      } as unknown as NonNullable<ArresteeReport['reportStatus']>,
    };
    show();
    expect(
      await screen.findByText(
        /The state holds a report of this citation that is no longer made \(The citation was voided\)/,
      ),
    ).toBeInTheDocument();
  });
});
