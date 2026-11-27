// Print and Export show only where the server would hand the file out, save it under the server's name, and show a
// refusal as the server words it.
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { CurrentUser } from '../auth/session';
import { ExportCsvButton, PrintReportButton } from './DownloadButtons';

const user = (...permissions: string[]) => ({ userId: 'u1', permissions }) as unknown as CurrentUser;
const pdf = () =>
  Promise.resolve({
    data: new Blob(['%PDF'], { type: 'application/pdf' }),
    response: new Response(null, {
      status: 200,
      headers: { 'Content-Disposition': `attachment; filename*=UTF-8''incident-7.pdf` },
    }),
  });

beforeEach(() => {
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:x'), revokeObjectURL: vi.fn() }));
});
afterEach(() => vi.unstubAllGlobals());

describe('who sees Print and Export', () => {
  it('shows Print with records.print and the record type read permission, and not without either', () => {
    const { rerender } = render(
      <PrintReportButton
        user={user('records.print', 'incident.read')}
        readPermission="incident.read"
        print={pdf}
        fallbackName="x.pdf"
      />,
    );
    expect(screen.getByRole('button', { name: 'Print report' })).toBeInTheDocument();
    rerender(
      <PrintReportButton
        user={user('incident.read')}
        readPermission="incident.read"
        print={pdf}
        fallbackName="x.pdf"
      />,
    );
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    // A switched-off module's read permission is not on /auth/me, so its print does not show either.
    rerender(
      <PrintReportButton user={user('records.print')} readPermission="arrest.read" print={pdf} fallbackName="x.pdf" />,
    );
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('shows Export with records.export and the list read permission only', () => {
    const { rerender } = render(
      <ExportCsvButton
        user={user('records.export', 'incident.read')}
        readPermission="incident.read"
        exportList={pdf}
        fallbackName="x.csv"
      />,
    );
    expect(screen.getByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
    rerender(
      <ExportCsvButton
        user={user('records.print', 'incident.read')}
        readPermission="incident.read"
        exportList={pdf}
        fallbackName="x.csv"
      />,
    );
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });
});

describe('a download', () => {
  it('saves the file under the server name, and says so', async () => {
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    render(
      <PrintReportButton
        user={user('records.print', 'incident.read')}
        readPermission="incident.read"
        print={pdf}
        fallbackName="x.pdf"
        hasUnsavedChanges
      />,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Print report' }));
    expect(await screen.findByText(/Downloaded incident-7\.pdf\. It shows the saved record/)).toBeInTheDocument();
    expect(click).toHaveBeenCalledOnce();
    click.mockRestore();
  });

  it('shows the server refusal as it words it, and saves nothing', async () => {
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const refused = () =>
      Promise.resolve({
        error: {
          code: 'refused',
          title: 'Too many rows to export',
          detail: 'Narrow the filters to 5,000 rows or fewer.',
        },
        response: new Response(null, { status: 422 }),
      });
    render(
      <ExportCsvButton
        user={user('records.export', 'incident.read')}
        readPermission="incident.read"
        exportList={refused}
        fallbackName="x.csv"
      />,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Export to CSV' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Narrow the filters to 5,000 rows or fewer.');
    expect(click).not.toHaveBeenCalled();
    click.mockRestore();
  });
});

describe('after a download', () => {
  it('keeps the note of the file it downloaded, whatever is typed or saved later', async () => {
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const props = {
      user: user('records.print', 'incident.read'),
      readPermission: 'incident.read',
      print: pdf,
      fallbackName: 'x.pdf',
    };
    const { rerender } = render(<PrintReportButton {...props} hasUnsavedChanges={false} />);
    await userEvent.click(screen.getByRole('button', { name: 'Print report' }));
    const status = await screen.findByText('Downloaded incident-7.pdf.');
    rerender(<PrintReportButton {...props} hasUnsavedChanges />);
    expect(status).toHaveTextContent(/^Downloaded incident-7\.pdf\.$/);
    click.mockRestore();
  });

  it('gives the focus back to the button when a refusal is dismissed', async () => {
    const refused = () =>
      Promise.resolve({
        error: { code: 'forbidden', title: 'Forbidden' },
        response: new Response(null, { status: 403 }),
      });
    render(
      <ExportCsvButton
        user={user('records.export', 'incident.read')}
        readPermission="incident.read"
        exportList={refused}
        fallbackName="x.csv"
      />,
    );
    const button = screen.getByRole('button', { name: 'Export to CSV' });
    await userEvent.click(button);
    await userEvent.click(await screen.findByRole('button', { name: 'Dismiss message' }));
    expect(button).toHaveFocus();
  });

  it('keeps its live region in the page before anything is downloaded', () => {
    render(
      <PrintReportButton
        user={user('records.print', 'incident.read')}
        readPermission="incident.read"
        print={pdf}
        fallbackName="x.pdf"
      />,
    );
    expect(screen.getByRole('status')).toBeInTheDocument();
  });
});
