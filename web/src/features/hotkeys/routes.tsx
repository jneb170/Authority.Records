// The "My shortcuts" screen's route (roadmap 5.3). Every signed-in user may set their own shortcuts, so there is no
// permission gate beyond signing in; the server answers each user with their own only.
import { createRoute } from '@tanstack/react-router';
import { signedInRoute } from '../../routes/base';
import { HotkeySettingsScreen } from './HotkeySettingsScreen';

const hotkeys = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/settings/shortcuts',
  component: HotkeySettingsScreen,
});

export const hotkeyRoutes = [hotkeys] as const;
