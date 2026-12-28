import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { CurrentUser } from '../auth/session';
import { SignInSettingsBanner } from './SignInSettingsBanner';

const user = (signInSettingsBelowPolicy: boolean | undefined) =>
  ({ userId: 'u', permissions: [], roles: [], signInSettingsBelowPolicy }) as unknown as CurrentUser;

describe('SignInSettingsBanner', () => {
  it('says so to a user the server names it for, with nothing to dismiss it', () => {
    render(<SignInSettingsBanner user={user(true)} />);
    expect(screen.getByRole('status')).toHaveTextContent(
      'This server’s sign-in settings do not meet the CJIS Security Policy.',
    );
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it.each([false, undefined])('shows nothing to anybody else (%s)', (below) => {
    const { container } = render(<SignInSettingsBanner user={user(below)} />);
    expect(container).toBeEmptyDOMElement();
  });
});
