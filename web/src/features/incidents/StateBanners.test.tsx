import { render, screen } from '@testing-library/react';
import type { Incident } from './api';
import type { ApprovalPolicy } from './review/approval';
import { StateBanners } from './StateBanners';

const incident = (over: Partial<Incident> = {}) =>
  ({
    id: 'i',
    recordNumber: '2026-000001',
    status: 'Draft',
    isDeleted: false,
    isVoided: false,
    reviewStatus: 'NotSubmitted',
    ...over,
  }) as Incident;
const show = (i: Incident, approval: ApprovalPolicy) =>
  render(<StateBanners incident={i} zone="America/Chicago" clock="24h" approval={approval} />);

describe('review banners say only what the agency setting makes true', () => {
  it('tells a draft it needs approval only where approval is required', () => {
    show(incident(), 'required');
    expect(screen.getByText('Needs approval')).toBeInTheDocument();
  });

  it('names both ways forward while the setting is unknown, and links to the classic view', () => {
    show(incident(), 'unknown');
    expect(screen.queryByText('Needs approval')).not.toBeInTheDocument();
    expect(screen.getByText(/Where review is off, open it there/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'the classic view' })).toHaveAttribute('href', '/incidents/2026-000001');
  });

  it('shows no review banner on a draft where review is off', () => {
    const { container } = show(incident(), 'off');
    expect(container).toBeEmptyDOMElement();
  });

  it('says a reopened report needs approval again only where it does', () => {
    const reopened = incident({ status: 'Open', reviewStatus: 'Reopened', reopenedAtUtc: '2026-11-26T10:00:00Z' });
    show(reopened, 'required');
    expect(screen.getByText('Reopened: needs approval again')).toBeInTheDocument();
  });

  it('shows a reopened report as reopened, with no approval asked, where review is off', () => {
    const reopened = incident({ status: 'Open', reviewStatus: 'Reopened', reopenedAtUtc: '2026-11-26T10:00:00Z' });
    show(reopened, 'off');
    expect(screen.getByText('Reopened report')).toBeInTheDocument();
    expect(screen.queryByText(/approval/)).not.toBeInTheDocument();
  });
});
