// The Help page (roadmap 1.6, control SA-5). Anybody signed in, a Super user and a session in no agency too: it shows no
// record and asks the server for nothing.
import { createRoute } from '@tanstack/react-router';
import { signedInRoute } from '../../routes/base';
import { HelpScreen } from './HelpScreen';

const help = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/help',
  component: HelpScreen,
});

export const helpRoutes = [help] as const;
