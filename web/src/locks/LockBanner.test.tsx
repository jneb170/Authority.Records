import { useMemo, useRef, useState } from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { axe } from 'vitest-axe';
import { agencySettingsQuery, type AgencySettings } from '../api/agency';
import { ApiProblem } from '../api/problems';
import { AppFrame } from '../layout/AppFrame';
import { LockBanner, type LockBannerProps } from './LockBanner';
import { lockEvents } from './lockEvents';
import { useRecordLock, type LockRoutes } from './useRecordLock';

const reyes = { userId: 'u2', displayName: 'D. Reyes' };

const heldByReyes = (canTakeOver: boolean) =>
  new ApiProblem(409, {
    code: 'record.locked',
    detail: 'D. Reyes is editing this incident. Try again when they release it.',
    lockedBy: reyes,
    canTakeOver,
  });

const takenOverByPatel = new ApiProblem(409, {
  code: 'record.lock.ownership',
  detail: 'S. Patel took over your lock on this incident.',
  takenOver: {
    userId: 'u3',
    displayName: 'S. Patel',
    takenAt: '2026-11-26T18:05:00+00:00',
    reason: 'Officer off shift',
  },
});

function routes(overrides: Partial<LockRoutes> = {}): LockRoutes {
  return {
    acquire: vi.fn(async () => undefined),
    renew: vi.fn(async () => undefined),
    release: vi.fn(async () => undefined),
    releaseUrl: '/api/v1/incidents/1/lock',
    takeOver: vi.fn(async () => undefined),
    ...overrides,
  };
}

type HarnessProps = Omit<LockBannerProps, 'lock'> & {
  routes: LockRoutes;
  changed?: () => unknown;
  /** Inside the app's frame, whose action slot the bar renders into (roadmap 1.23 D14). */
  framed?: boolean;
};

/** A screen over the banner. Once it has taken a lock over, its record reads as held by this user. */
function Harness({ framed, ...props }: HarnessProps) {
  return framed ? (
    <AppFrame nav={null} header={null}>
      <Screen {...props} />
    </AppFrame>
  ) : (
    <Screen {...props} />
  );
}

function Screen({ routes: r, changed, holder, ...props }: HarnessProps) {
  const [mine, setMine] = useState(false);
  // Calls the test's routes when used, so a test can swap one (`r.renew = …`) after rendering.
  const ours = useRef(false);
  const routesSeen = useMemo<LockRoutes>(
    () => ({
      acquire: () => (ours.current ? Promise.resolve() : r.acquire()), // after a take-over, the lock is ours
      renew: () => r.renew(),
      release: () => r.release(),
      releaseUrl: r.releaseUrl,
      takeOver: r.takeOver
        ? async (reason) => {
            await r.takeOver?.(reason);
            ours.current = true;
            setMine(true);
          }
        : undefined,
    }),
    [r],
  );
  const lock = useRecordLock('incident:1', 600, routesSeen, changed);
  const shown = mine ? { isYou: true } : holder;
  return (
    <>
      <LockBanner {...props} holder={shown} lock={lock} form="record" />
      <form id="record" aria-label="Record">
        <label>
          Description
          <input name="description" defaultValue="As saved" readOnly={lock.mode !== 'editing'} />
        </label>
      </form>
    </>
  );
}

function renderBanner(props: HarnessProps) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(agencySettingsQuery.queryKey, {
    timeZoneId: 'America/Chicago',
    timeDisplayFormat: '24h',
  } as AgencySettings);
  const view = render(
    <QueryClientProvider client={client}>
      <Harness {...props} />
    </QueryClientProvider>,
  );
  return {
    ...view,
    rerenderWith: (next: Partial<HarnessProps>) =>
      view.rerender(
        <QueryClientProvider client={client}>
          <Harness {...props} {...next} />
        </QueryClientProvider>,
      ),
  };
}

const takeOverButton = () => screen.queryByRole('button', { name: /Take over the lock/ });

describe('LockBanner take-over', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('offers Modify on a record someone else holds, and no take-over until the server allows it', async () => {
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(false))) });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    expect(screen.getByText('Read only while another user edits it.')).toBeInTheDocument();
    expect(takeOverButton()).toBeNull();

    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('D. Reyes is editing this incident');
    expect(screen.getByText('Read only while D. Reyes edits it.')).toBeInTheDocument();
    expect(takeOverButton()).toBeNull();
  });

  it('names no holder and offers no take-over to a user without records.read, whom the server tells neither (#342)', async () => {
    const unnamed = new ApiProblem(409, {
      code: 'record.locked',
      detail: 'Another user is editing this incident. Try again when they release it.',
      lockedBy: null,
      canTakeOver: false,
    });
    const r = routes({ acquire: vi.fn(async () => Promise.reject(unnamed)) });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Another user is editing this incident');
    expect(screen.getByText('Read only while another user edits it.')).toBeInTheDocument();
    expect(takeOverButton()).toBeNull();
    expect(r.takeOver).not.toHaveBeenCalled();
  });

  it('offers take-over only to a user who may edit the record, and not where the API cannot take over', async () => {
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))) });
    const view = renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(await screen.findByRole('button', { name: /Take over the lock/ })).toBeInTheDocument();

    view.rerenderWith({ canEdit: false }); // the record left Draft or Open, or a role changed
    expect(takeOverButton()).toBeNull();
    expect(screen.queryByRole('button', { name: 'Modify' })).toBeNull();
  });

  it('asks for a reason in a dialog that names whose lock it is, then edits from the newest read', async () => {
    let reread: () => void = () => {};
    const changed = vi.fn(() => new Promise<void>((resolve) => (reread = resolve)));
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))) });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true, changed });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    act(() => reread());
    await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));

    const dialog = screen.getByRole('dialog', { name: 'Take over D. Reyes’s lock?' });
    const reason = screen.getByRole('textbox', { name: /Reason/ });
    expect(reason).toHaveFocus();
    expect(reason).toHaveAccessibleName(/^Reason\s*\(required\)$/);
    expect(dialog).toHaveTextContent('D. Reyes is editing this record');
    expect((await axe(dialog)).violations).toEqual([]);

    // A reason is required: nothing is sent without one.
    await userEvent.click(screen.getByRole('button', { name: 'Take over and edit' }));
    expect(reason).toHaveAttribute('aria-invalid', 'true');
    expect(reason).toHaveAccessibleDescription(/Give a reason for taking over the lock\./);
    expect(r.takeOver).not.toHaveBeenCalled();

    // Keyboard first: type the reason and press Enter.
    await userEvent.type(reason, '  Officer off shift  {Enter}');
    expect(r.takeOver).toHaveBeenCalledWith('Officer off shift');
    expect(screen.getByRole('button', { name: 'Taking over…' })).toBeDisabled();
    expect(screen.queryByText('You are editing.', { exact: false })).toBeNull(); // not before the newest read

    act(() => reread());
    expect(await screen.findByText(/You are editing/)).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('You took over D. Reyes’s lock.');
    expect(screen.queryByRole('dialog')).toBeNull();
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Description' })).toHaveFocus());
  });

  it('keeps the dialog open for a refused reason, and closes it to say why when the take-over is refused', async () => {
    const takeOver = vi
      .fn<(reason: string) => Promise<unknown>>()
      .mockRejectedValueOnce(
        new ApiProblem(400, { code: 'validation', errors: { Reason: ['The reason can be at most 250 characters.'] } }),
      )
      .mockRejectedValueOnce(
        new ApiProblem(409, {
          code: 'record.lock.takeover.conflict',
          detail: 'Someone else took over or changed this lock first. Reload and try again.',
        }),
      );
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))), takeOver });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));
    const reason = screen.getByRole('textbox', { name: /Reason/ });
    await userEvent.type(reason, 'Long reason{Enter}');
    expect(await screen.findByText('The reason can be at most 250 characters.')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Take over and edit' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await waitFor(() => expect(screen.getByRole('alert').parentElement).toHaveFocus()); // not lost to the page
    expect(screen.getByRole('alert')).toHaveTextContent('Could not take over the lock');
    expect(screen.getByRole('alert')).toHaveTextContent('Someone else took over or changed this lock first');
    expect(takeOverButton()).toBeNull();
  });

  it('Escape cancels the dialog without sending anything', async () => {
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))) });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(r.takeOver).not.toHaveBeenCalled();
  });

  it('tells the former holder who took the lock, when and why, and keeps what they typed', async () => {
    const onRelease = vi.fn();
    const r = routes();
    renderBanner({ routes: r, holder: undefined, canEdit: true, onRelease });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    const description = screen.getByRole('textbox', { name: 'Description' });
    await userEvent.clear(description);
    await userEvent.type(description, 'My unsaved words');

    // The screen's save is refused: the HTTP client reports it, and the banner takes it from there.
    act(() => lockEvents.reportProblem(takenOverByPatel, 'http://localhost/api/v1/incidents/1'));

    const notice = await screen.findByRole('alert');
    expect(notice).toHaveTextContent('S. Patel took over your lock');
    expect(notice).toHaveTextContent('on Nov 26, 2026, 12:05 CST');
    expect(notice).toHaveTextContent('Their reason: “Officer off shift”');
    expect(notice).toHaveTextContent('They stay on screen, read only, so you can copy them');
    expect(description).toHaveValue('My unsaved words');
    expect(description).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: /Save/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull(); // no way to save the stale edit

    await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(onRelease).toHaveBeenCalled();
    expect((await axe(document.body)).violations).toEqual([]);
  });

  it('without the screen’s own discard, showing the newest version leaves the lost state without a release', async () => {
    const r = routes({ renew: vi.fn(async () => Promise.reject(takenOverByPatel)) });
    const view = renderBanner({ routes: r, holder: undefined, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    view.rerenderWith({ holder: { isYou: true } }); // read again after Modify: the lock is this user's
    expect(r.renew).not.toHaveBeenCalled();
    // A later read shows another user holding the lock while this screen edits: the banner asks the server now.
    view.rerenderWith({ holder: { isYou: false } });
    expect(await screen.findByText('S. Patel took over your lock')).toBeInTheDocument();
    expect(r.renew).toHaveBeenCalledTimes(1);

    await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(r.release).not.toHaveBeenCalled();
    expect(screen.getByText('Read only while another user edits it.')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).toBeNull(); // the refusal is over once the user has left it
  });

  it('links to the classic page only for a record type the API cannot take a lock over on', () => {
    const view = renderBanner({
      routes: routes({ releaseUrl: '/api/v1/cases/1/lock', takeOver: undefined }),
      holder: { isYou: false },
      canEdit: true,
      classicHref: '/incidents/10000/case',
    });
    expect(screen.getByRole('link', { name: /classic view to take over/ })).toHaveAttribute(
      'href',
      '/incidents/10000/case',
    );
    view.unmount();

    renderBanner({ routes: routes(), holder: { isYou: false }, canEdit: true, classicHref: '/incidents/10000' });
    expect(screen.queryByRole('link', { name: /classic view/ })).toBeNull();
  });

  it('keeps the record\'s own Modify label after the lock lapses, and "Modify again" only by default', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      renderBanner({ routes: routes(), holder: undefined, canEdit: true, modifyLabel: 'Correct issued citation…' });
      expect(screen.queryByRole('button', { name: 'Modify' })).toBeNull();
      await userEvent.click(screen.getByRole('button', { name: 'Correct issued citation…' }));
      await act(async () => vi.advanceTimersByTime(601_000)); // the lock lapses
      expect(screen.getByText('Your lock lapsed')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Correct issued citation…' })).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Modify again' })).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('never takes over with an unsaved edit on screen: Modify again keeps it, take-over comes from a clean view', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const acquire = vi.fn<() => Promise<unknown>>().mockResolvedValueOnce(undefined);
      const r = routes({ acquire });
      const view = renderBanner({ routes: r, holder: undefined, canEdit: true });
      await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
      await act(async () => vi.advanceTimersByTime(601_000)); // the lock lapses with the edit on screen
      expect(screen.getByText('Your lock lapsed')).toBeInTheDocument();

      acquire.mockRejectedValue(heldByReyes(true));
      r.renew = vi.fn(async () => Promise.reject(new ApiProblem(409, { code: 'record.lock.required' })));
      view.rerenderWith({ holder: { isYou: false } });
      await userEvent.click(screen.getByRole('button', { name: 'Modify again' }));
      expect(await screen.findByText(/D. Reyes is editing this incident/)).toBeInTheDocument();
      expect(screen.getByText('Your lock lapsed')).toBeInTheDocument(); // still protected
      expect(takeOverButton()).toBeNull();

      await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
      await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
      expect(await screen.findByRole('button', { name: /Take over the lock/ })).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });

  it('heads a take-over the server refuses as a take-over, whatever its code', async () => {
    const r = routes({
      acquire: vi.fn(async () => Promise.reject(heldByReyes(true))),
      takeOver: vi.fn(async () =>
        Promise.reject(
          new ApiProblem(403, {
            code: 'forbidden',
            detail: "Your agency does not let your role take over another user's lock.",
          }),
        ),
      ),
    });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Reason/ }), 'Records review{Enter}');
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(screen.getByRole('alert')).toHaveTextContent(
      "Your agency does not let your role take over another user's lock.",
    );
    expect(takeOverButton()).toBeNull();
  });

  it('takes a refusal that names someone other than the holder the record now shows as out of date', async () => {
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))) });
    const view = renderBanner({ routes: r, holder: { isYou: false, userId: 'u2' }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(await screen.findByRole('button', { name: /Take over the lock/ })).toBeInTheDocument();
    expect(screen.getByText('Read only while D. Reyes edits it.')).toBeInTheDocument();

    view.rerenderWith({ holder: { isYou: false, userId: 'u7' } }); // D. Reyes released, someone else locked it
    expect(takeOverButton()).toBeNull();
    expect(screen.queryByText(/D. Reyes/)).toBeNull();
    expect(screen.getByText('Read only while another user edits it.')).toBeInTheDocument();

    view.rerenderWith({ holder: undefined }); // and released it: nobody's refusal applies
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.getByText('Not locked.')).toBeInTheDocument();
  });

  it('stops a take-over whose lock changed hands while the dialog was open, and offers the new holder instead', async () => {
    const patel = new ApiProblem(409, {
      code: 'record.locked',
      detail: 'S. Patel is editing this incident. Try again when they release it.',
      lockedBy: { userId: 'u3', displayName: 'S. Patel' },
      canTakeOver: true,
    });
    const acquire = vi.fn<() => Promise<unknown>>().mockRejectedValueOnce(heldByReyes(true)).mockRejectedValue(patel);
    const r = routes({ acquire });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Reason/ }), 'Reyes is off shift{Enter}');
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(r.takeOver).not.toHaveBeenCalled();
    expect(screen.getByRole('alert')).toHaveTextContent('S. Patel is editing this incident');
    await userEvent.click(screen.getByRole('button', { name: /Take over the lock/ }));
    expect(screen.getByRole('dialog', { name: 'Take over S. Patel’s lock?' })).toBeInTheDocument();
  });

  it('keeps the dialog and the reason through a failure worth retrying', async () => {
    const takeOver = vi
      .fn<(reason: string) => Promise<unknown>>()
      .mockRejectedValueOnce(new ApiProblem(429, { code: 'rate-limited', detail: 'Wait a minute and try again.' }))
      .mockResolvedValueOnce(undefined);
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))), takeOver });
    renderBanner({ routes: r, holder: { isYou: false }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));
    const reason = screen.getByRole('textbox', { name: /Reason/ });
    await userEvent.type(reason, 'Officer off shift{Enter}');
    expect(await screen.findByText('Wait a minute and try again.')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    expect(reason).toHaveValue('Officer off shift');
    await userEvent.click(screen.getByRole('button', { name: 'Take over and edit' }));
    expect(await screen.findByText(/You are editing/)).toBeInTheDocument();
  });

  it('lets the lock go again when the record is not read again after a take-over, keeping the dialog and reason', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      // Modify and the check before the take-over are refused; the lock after it is ours.
      const acquire = vi
        .fn<() => Promise<unknown>>()
        .mockRejectedValueOnce(heldByReyes(true))
        .mockRejectedValueOnce(heldByReyes(true))
        .mockResolvedValue(undefined);
      const r = routes({ acquire });
      // A screen whose re-read never lands: its record keeps showing D. Reyes.
      const client = new QueryClient();
      client.setQueryData(agencySettingsQuery.queryKey, {
        timeZoneId: 'UTC',
        timeDisplayFormat: '24h',
      } as AgencySettings);
      function Stale() {
        const lock = useRecordLock('incident:1', 600, r);
        return <LockBanner lock={lock} holder={{ isYou: false }} canEdit form="record" />;
      }
      render(
        <QueryClientProvider client={client}>
          <Stale />
        </QueryClientProvider>,
      );
      await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
      await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));
      await userEvent.type(screen.getByRole('textbox', { name: /Reason/ }), 'Officer off shift{Enter}');
      expect(r.takeOver).toHaveBeenCalled();
      await act(async () => vi.advanceTimersByTime(15_000));
      expect(
        await screen.findByText(/could not be read, so the lock was let go again and nobody holds it now/),
      ).toBeInTheDocument();
      expect(screen.getByRole('textbox', { name: /Reason/ })).toHaveValue('Officer off shift');
      expect(screen.queryByText(/You are editing/)).toBeNull();
      expect(r.release).toHaveBeenCalledTimes(1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('shows a refused Modify even before the record is read again, and only then takes it as out of date', async () => {
    const r = routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))) });
    const view = renderBanner({ routes: r, holder: undefined, canEdit: true }); // the read said free
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('D. Reyes is editing this incident');
    view.rerenderWith({ holder: { isYou: false } }); // read again: held
    expect(screen.getByRole('alert')).toHaveTextContent('D. Reyes is editing this incident');
    view.rerenderWith({ holder: undefined }); // read again: released since
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('does not renew right after Modify on a record the last read showed someone else holding', async () => {
    const r = routes();
    const view = renderBanner({ routes: r, holder: { isYou: false }, canEdit: true }); // they have let it go since
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(await screen.findByText(/You are editing/)).toBeInTheDocument();
    view.rerenderWith({ holder: { isYou: false } });
    expect(r.renew).not.toHaveBeenCalled();
  });

  it('moves focus to a refusal naming a new holder once the record is read again and shows it', async () => {
    const patel = new ApiProblem(409, {
      code: 'record.locked',
      detail: 'S. Patel is editing this incident. Try again when they release it.',
      lockedBy: { userId: 'u3', displayName: 'S. Patel' },
      canTakeOver: true,
    });
    const acquire = vi.fn<() => Promise<unknown>>().mockRejectedValueOnce(heldByReyes(true)).mockRejectedValue(patel);
    const view = renderBanner({ routes: routes({ acquire }), holder: { isYou: false, userId: 'u2' }, canEdit: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    await userEvent.click(await screen.findByRole('button', { name: /Take over the lock/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Reason/ }), 'Reyes is off shift{Enter}');
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(screen.queryByRole('alert')).toBeNull(); // the record still shows D. Reyes: Patel's refusal is not yet shown
    view.rerenderWith({ holder: { isYou: false, userId: 'u3' } });
    await waitFor(() => expect(screen.getByRole('alert').parentElement).toHaveFocus());
    expect(screen.getByRole('alert')).toHaveTextContent('S. Patel is editing this incident');
  });
});

describe('LockBanner Modify', () => {
  it('leaves Modify to the screen where it asks first, and takes no lock itself (1.1 PR 3)', async () => {
    const r = routes();
    const onModify = vi.fn();
    renderBanner({ routes: r, holder: undefined, canEdit: true, onModify });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(onModify).toHaveBeenCalledTimes(1);
    expect(r.acquire).not.toHaveBeenCalled();
  });
});

describe('LockBanner in the action slot (roadmap 1.23 PR 6a)', () => {
  const slot = () => document.getElementById('main-actions') as HTMLElement;
  const form = () => screen.getByRole('form', { name: 'Record' });
  /** Whether `a` comes after `b` in the document: the slot follows the form, so Tab reaches it after the last field. */
  const follows = (a: Element, b: Element) => (b.compareDocumentPosition(a) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;

  it('shows Viewing with Modify in the slot after the form, then Editing with the clock, Release and Save', async () => {
    renderBanner({ routes: routes(), holder: undefined, canEdit: true, framed: true });
    const viewing = screen.getByRole('group', { name: 'Viewing' });
    expect(slot()).toContainElement(viewing);
    expect(viewing).toHaveTextContent('Viewing');
    expect(viewing).toHaveTextContent('Not locked.');
    expect(follows(viewing, form())).toBe(true);

    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    const editing = await screen.findByRole('group', { name: 'Editing' });
    expect(slot()).toContainElement(editing);
    expect(editing).toHaveTextContent(/Editing\s*You are editing\. The lock lapses in 10:00 without input\./);
    expect(slot()).toContainElement(screen.getByRole('button', { name: 'Release' }));
    expect(screen.queryByRole('group', { name: 'Viewing' })).toBeNull();
    expect((await axe(document.body)).violations).toEqual([]);
  });

  it('still submits the form its form attribute names from the slot', async () => {
    renderBanner({ routes: routes(), holder: undefined, canEdit: true, framed: true });
    const submitted = vi.fn((e: Event) => e.preventDefault());
    form().addEventListener('submit', submitted);
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    const save = await screen.findByRole('button', { name: 'Save' });
    expect(slot()).toContainElement(save);
    expect(save).toHaveAttribute('form', 'record');
    await userEvent.click(save);
    expect(submitted).toHaveBeenCalledTimes(1);
  });

  it('renders in place where there is no frame', async () => {
    renderBanner({ routes: routes(), holder: undefined, canEdit: true });
    expect(document.getElementById('main-actions')).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(follows(form(), await screen.findByRole('group', { name: 'Editing' }))).toBe(true);
  });

  it('keeps the read-only state above the form, in place, for a user who may not edit the record', () => {
    renderBanner({ routes: routes(), holder: { isYou: false, name: 'D. Reyes' }, canEdit: false, framed: true });
    const viewing = screen.getByRole('group', { name: 'Viewing' });
    expect(slot().querySelectorAll(':scope > * > *')).toHaveLength(0);
    expect(follows(form(), viewing)).toBe(true);
    expect(viewing).toHaveTextContent('Read only while D. Reyes edits it.');
    expect(screen.queryByRole('button', { name: 'Modify' })).toBeNull();
  });

  it('puts the lapse warning above the row, and the lapsed notice in its place, in the slot', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      renderBanner({ routes: routes(), holder: undefined, canEdit: true, framed: true });
      await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
      await act(async () => vi.advanceTimersByTime(545_000)); // under a minute left
      const warning = screen.getByText(/^Your lock lapses in \d+ seconds$/).closest('[role="alert"], [role="status"]');
      expect(warning).not.toBeNull();
      expect(slot()).toContainElement(warning as HTMLElement);
      expect(follows(screen.getByRole('group', { name: 'Editing' }), warning as Element)).toBe(true);
      expect(slot()).toContainElement(screen.getByRole('button', { name: 'Keep editing' }));

      await act(async () => vi.advanceTimersByTime(60_000)); // the lock lapses
      expect(slot()).toHaveTextContent('Your lock lapsed');
      expect(slot()).toContainElement(screen.getByRole('button', { name: 'Modify again' }));
      expect(screen.queryByRole('group', { name: 'Editing' })).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('puts the taken-over notice and its action in the slot', async () => {
    renderBanner({ routes: routes(), holder: undefined, canEdit: true, framed: true });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    act(() => lockEvents.reportProblem(takenOverByPatel, 'http://localhost/api/v1/incidents/1'));
    const notice = await screen.findByRole('alert');
    expect(slot()).toContainElement(notice);
    expect(notice).toHaveTextContent('S. Patel took over your lock');
    expect(slot()).toContainElement(screen.getByRole('button', { name: 'Show the newest version' }));
  });

  it('puts a refused Modify, with its take-over offer, in the slot beside the button that was pressed', async () => {
    renderBanner({
      routes: routes({ acquire: vi.fn(async () => Promise.reject(heldByReyes(true))) }),
      holder: { isYou: false, userId: 'u2' },
      canEdit: true,
      framed: true,
    });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(slot()).toContainElement(await screen.findByRole('button', { name: /Take over the lock/ }));
    expect(slot()).toHaveTextContent('Could not lock the record');
  });

  it('disables Save with the reason beside it while the screen says Save would strand a subform', async () => {
    const view = renderBanner({
      routes: routes(),
      holder: undefined,
      canEdit: true,
      framed: true,
      saveBlocked: 'Save or cancel the NIBRS entry you are writing first.',
    });
    await userEvent.click(screen.getByRole('button', { name: 'Modify' }));
    const save = await screen.findByRole('button', { name: 'Save' });
    expect(save).toBeDisabled();
    expect(save).toHaveAccessibleDescription('Save or cancel the NIBRS entry you are writing first.');
    expect(screen.getByRole('button', { name: 'Release' })).toBeEnabled();

    view.rerenderWith({ saveBlocked: undefined });
    expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
    expect(screen.queryByText('Save or cancel the NIBRS entry you are writing first.')).toBeNull();
  });
});
