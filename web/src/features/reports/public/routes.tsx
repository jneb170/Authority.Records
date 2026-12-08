// The public outputs' routes (roadmap 1.21, D37 to D43; spec "UI (React)"): the outputs prepared and issued, preparing the
// media blotter and public statistics, and a prepared output. Every one needs reports.public: anyone else gets "Page not
// found", and where the agency has switched Reports off, the page says so (requireRead, layout/areas.ts). The server still
// decides who may prepare (the agency's preparer roles and the restricted permissions) and who may issue.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../../auth/permissions';
import { requireRead } from '../../../layout/areas';
import { signedInRoute } from '../../../routes/base';
import { PreparedOutputScreen } from './PreparedOutputScreen';
import { PrepareBlotterScreen } from './PrepareBlotterScreen';
import { PrepareStatisticsScreen } from './PrepareStatisticsScreen';
import { PublicOutputsScreen } from './PublicOutputsScreen';
import { blotterSearch, statisticsSearch } from './publicSearch';

/** ModuleCatalog.Reports. */
const reportsModule = 'reports';
type Context = { context: { user: Parameters<typeof requireRead>[0] } };
const readable = ({ context }: Context) => requireRead(context.user, Permissions.reportsPublic, reportsModule);

const outputs = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/public',
  beforeLoad: readable,
  validateSearch: z.object({}),
  component: PublicOutputsScreen,
});

const blotter = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/public/blotter',
  beforeLoad: readable,
  validateSearch: blotterSearch,
  component: function PrepareBlotterRoute() {
    const search = blotter.useSearch();
    // Keyed on the day asked for, so a correction's link starts the form from its own day.
    return <PrepareBlotterScreen key={search.date ?? ''} search={search} />;
  },
});

const statistics = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/public/statistics',
  beforeLoad: readable,
  validateSearch: statisticsSearch,
  component: function PrepareStatisticsRoute() {
    const search = statistics.useSearch();
    return <PrepareStatisticsScreen key={JSON.stringify(search)} search={search} />;
  },
});

const prepared = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/public/prepared/$id',
  beforeLoad: readable,
  validateSearch: z.object({}),
  component: function PreparedOutputRoute() {
    const { id } = prepared.useParams();
    return <PreparedOutputScreen key={id} id={id} />;
  },
});

export const publicOutputRoutes = [outputs, blotter, statistics, prepared] as const;
