// The custom report builder's routes (roadmap 1.28; spec "UI (React)"): a new report (?from= a saved report to copy), a
// saved report, and the agency code groups. The builder needs reports.build; a saved report and the code groups need
// reports.run (a sharee runs a report shared with them without building). Anyone else gets "Page not found", and where
// the agency has switched Reports off, the page says so (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../../auth/permissions';
import { requireRead } from '../../../layout/areas';
import { signedInRoute } from '../../../routes/base';
import { BuilderScreen } from './BuilderScreen';
import { CodeGroupsScreen } from './CodeGroupsScreen';

/** ModuleCatalog.Reports. */
const reportsModule = 'reports';
type Context = { context: { user: Parameters<typeof requireRead>[0] } };

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const builderSearch = z.object({ from: z.string().regex(uuid).optional().catch(undefined) });

const builder = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/builder',
  beforeLoad: ({ context }: Context) => {
    requireRead(context.user, Permissions.reportsRun, reportsModule);
    requireRead(context.user, Permissions.reportsBuild, reportsModule);
  },
  validateSearch: builderSearch,
  component: function BuilderRoute() {
    const { from } = builder.useSearch();
    return <BuilderScreen key={from ?? 'new'} fromId={from} />;
  },
});

const saved = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/saved/$id',
  beforeLoad: ({ context }: Context) => requireRead(context.user, Permissions.reportsRun, reportsModule),
  validateSearch: z.object({}),
  component: function SavedReportRoute() {
    const { id } = saved.useParams();
    return <BuilderScreen key={id} savedId={id} />;
  },
});

const codeGroups = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/reports/code-groups',
  beforeLoad: ({ context }: Context) => requireRead(context.user, Permissions.reportsRun, reportsModule),
  component: CodeGroupsScreen,
});

export const builderRoutes = [builder, saved, codeGroups] as const;
