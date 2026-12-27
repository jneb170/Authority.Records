// A visitor's role in the public demo, changed without leaving it (PUT /api/v1/auth/demo-role; Documents/specs/frontend-shell.md,
// "As built: the demo's role"). Each role is an account of the visitor's own, so a change is a new session as another user: everything
// cached belongs to the user left, the page loads afresh, and the other tabs start again. The server decides which roles there are
// and which accounts are the visitor's.
import type { QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { EditingInProgress, holdsShownOnce, page, tabEditing } from './activeAgency';
import { hidePage, type CurrentUser } from './session';
import { sessionEvents } from './sessionEvents';

export type DemoRole = components['schemas']['DemoRoleResponse'];

/**
 * Signs the visitor in to their account for `role`, then loads the page `whereTo` names for that user. Refused before it is sent
 * while this tab is editing, whose work the change would lose. Throws the server's refusal, and then nothing has changed.
 */
export async function changeDemoRole(
  queryClient: QueryClient,
  role: string,
  whereTo: (user: CurrentUser) => string,
): Promise<void> {
  if (tabEditing() || holdsShownOnce())
    throw new EditingInProgress('Save or discard what you are working on before you switch role.');
  const user = await unwrap(() => api.PUT('/api/v1/auth/demo-role', { body: { role } }));
  // Before anything else: an answer still on its way to the user left (a 401, /auth/me) must not send this page to sign-in or to the start.
  sessionEvents.announceChangedUser(user.userId);
  // Nothing of this page can be used as the new user, should its load be stopped: it is hidden, and its antiforgery token, the last
  // user's, stays the one it sends.
  hidePage();
  queryClient.clear();
  page.load(whereTo(user));
}
