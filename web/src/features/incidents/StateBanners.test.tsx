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
  it('tells a draft it needs approval where approval is required, and leaves who may submit to the review panel', () => {
    show(incident(), 'required');
    expect(screen.getByText('Needs approval')).toBeInTheDocument();
    // Read to everyone who can open the report, so it tells nobody to submit: the review panel offers that to those
    // the server lets submit.
    expect(screen.queryByText(/Submit it/)).not.toBeInTheDocument();
    expect(screen.queryByText(/still to come/)).not.toBeInTheDocument();
  });

  it('sends nobody to the classic view to approve a draft: approving is in the review panel', () => {
    show(incident(), 'required');
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('shows no review banner on a draft where review is off, or before the review answers', () => {
    expect(show(incident(), 'off').container).toBeEmptyDOMElement();
    expect(show(incident(), 'unknown').container).toBeEmptyDOMElement();
  });

  it('promises no review screen that does not exist on a report waiting for review', () => {
    show(incident({ reviewStatus: 'Pending' }), 'required');
    expect(screen.getByText('Waiting for review')).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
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
