// My settings (roadmap 3.11 PR 9a, D30). Anybody signed in, a Super user and a session in no agency too: the server answers
// each with their own only, so there is nothing to gate. The shortcuts had a page of their own before: its address leads here.
import { createRoute, redirect } from '@tanstack/react-router';
import { signedInRoute } from '../../routes/base';
import { MySettingsScreen } from './MySettingsScreen';

const mySettings = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/settings',
  component: MySettingsScreen,
});

const myShortcuts = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/settings/shortcuts',
  beforeLoad: () => {
    throw redirect({ to: '/settings', replace: true });
  },
});

export const mySettingsRoutes = [mySettings, myShortcuts] as const;
