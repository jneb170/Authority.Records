// The Cases screens' routes. The queue's tab and page are search parameters (listSearch.ts); a case is addressed by
// its own id, as the API addresses it, and /cases/by-incident/{n} serves links that know only the incident's record
// number (the classic pages, the incident screen) and replaces itself with the id route. A user who cannot read cases,
// the module switched off or case.read not in their role, gets "Page not found" on every one of them (requireRead,
// layout/areas.ts). So does one who cannot read incidents: a case shows its incident, so the server reads cases only with
// both (RecordAccess.CanReadCases) and refuses every request of these screens without incident.read, and the classic
// case pages asked both (classic retirement A2, finding 12).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { CaseListScreen } from './CaseListScreen';
import { CaseByIncidentScreen, CaseScreen } from './CaseScreen';
import { caseListSearch, withDefaults } from './listSearch';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) => {
  requireRead(context.user, Permissions.caseRead, 'cases');
  requireRead(context.user, Permissions.incidentRead, 'incidents');
};

const list = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: readable,
  path: '/cases',
  validateSearch: caseListSearch,
  component: function CaseListRoute() {
    return <CaseListScreen params={withDefaults(list.useSearch())} />;
  },
});

// A static segment: the router ranks it before $caseId. It reads the incident first.
const byIncident = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: readable,
  path: '/cases/by-incident/$recordNumber',
  component: function CaseByIncidentRoute() {
    const { recordNumber } = byIncident.useParams();
    const n = Number(recordNumber);
    return <CaseByIncidentScreen key={recordNumber} recordNumber={Number.isSafeInteger(n) && n > 0 ? n : 0} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: readable,
  path: '/cases/$caseId',
  component: function CaseRoute() {
    const { caseId } = detail.useParams();
    return <CaseScreen key={caseId} id={caseId} />;
  },
});

export const caseRoutes = [list, byIncident, detail] as const;
