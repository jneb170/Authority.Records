// The reports routes (roadmap 1.21, spec "UI (React)"): the catalog, a standard report with its filters in the URL, a
// cell's drill-down, the daily activity report, and the custom report builder's (builder/routes.tsx). A user without
// reports.run gets "Page not found", and where the agency has switched Reports off, the page says so (requireRead,
// layout/areas.ts; ModuleCatalog.Reports is "reports").
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { DailyActivityScreen } from './DailyActivityScreen';
import { dailySearch } from './dailySearch';
import { ReportCatalogScreen } from './ReportCatalogScreen';
import { ReportCellRowsScreen } from './ReportCellRowsScreen';
import { cellSearch, reportSearch } from './reportSearch';
import { StandardReportScreen } from './StandardReportScreen';
import { builderRoutes } from './builder/routes';
import { publicOutputRoutes } from './public/routes';

/** ModuleCatalog.Reports. */
export const reportsModule = 'reports';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.reportsRun, reportsModule);

const catalog = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports',
  beforeLoad: readable,
  component: ReportCatalogScreen,
});

const standard = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/standard/$key',
  beforeLoad: readable,
  validateSearch: reportSearch,
  component: function StandardReportRoute() {
    const { key } = standard.useParams();
    // Keyed on the report, so another report starts with its own filters and results.
    return <StandardReportScreen key={key} reportKey={key} search={standard.useSearch()} />;
  },
});

const cellRows = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/standard/$key/rows',
  beforeLoad: readable,
  validateSearch: cellSearch,
  component: function ReportCellRowsRoute() {
    const { key } = cellRows.useParams();
    return <ReportCellRowsScreen reportKey={key} search={cellRows.useSearch()} />;
  },
});

const daily = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/daily-activity',
  beforeLoad: readable,
  validateSearch: dailySearch,
  component: function DailyActivityRoute() {
    return <DailyActivityScreen search={daily.useSearch()} />;
  },
});

export const reportRoutes = [catalog, standard, cellRows, daily, ...builderRoutes, ...publicOutputRoutes] as const;
