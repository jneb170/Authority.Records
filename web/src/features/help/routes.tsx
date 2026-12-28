// The Help pages (roadmap 1.6, control SA-5). Anybody signed in, a Super user and a session in no agency too: they show
// no record and ask the server for nothing of their own.
import { createRoute, redirect } from '@tanstack/react-router';
import { signedInRoute } from '../../routes/base';
import { taskAt } from './guides';
import { HelpScreen } from './HelpScreen';
import { HelpTaskScreen } from './HelpTaskScreen';

const help = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/help',
  // A task's address when every guide was on this one page (/app/help#officer-write-a-citation) leads to its page.
  beforeLoad: ({ location }) => {
    if (taskAt(location.hash)) throw redirect({ to: '/help/$task', params: { task: location.hash }, replace: true });
  },
  component: HelpScreen,
});

const helpTask = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/help/$task',
  component: function HelpTaskRoute() {
    const { task } = helpTask.useParams();
    return <HelpTaskScreen address={task} />;
  },
});

export const helpRoutes = [help, helpTask] as const;
