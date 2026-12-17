// The Relationships screen's routes (classic retirement B3), one per record type, each found by the record's number
// as the classic pages were (their addresses redirect here: ClassicRedirects.cs). A user who cannot read the record's
// type gets "Page not found", or "… is switched off" where the agency has switched its module off, as on the record's own
// screen; and so does one without records.read, which the relationships request needs (GetRecordRelationshipsQuery).
// Static segments: the router ranks them before the area's $id route.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { relationshipAreas, type RelationshipArea } from './api';
import { RelationshipsScreen } from './RelationshipsScreen';

type Context = { context: { user: Parameters<typeof requireRead>[0] } };

/** Who may open an area's Relationships screen: a reader of its record type who holds records.read. */
export const relationshipsReadable =
  (area: RelationshipArea) =>
  ({ context }: Context) => {
    const { read, module } = relationshipAreas[area];
    requireRead(context.user, read, module);
    requireRead(context.user, Permissions.recordsRead);
  };

const incidents = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: relationshipsReadable('incidents'),
  path: '/incidents/by-number/$recordNumber/relationships',
  component: function IncidentRelationshipsRoute() {
    return <RelationshipsScreen area="incidents" recordNumber={incidents.useParams().recordNumber} />;
  },
});

const arrests = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: relationshipsReadable('arrests'),
  path: '/arrests/by-number/$recordNumber/relationships',
  component: function ArrestRelationshipsRoute() {
    return <RelationshipsScreen area="arrests" recordNumber={arrests.useParams().recordNumber} />;
  },
});

const citations = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: relationshipsReadable('citations'),
  path: '/citations/by-number/$recordNumber/relationships',
  component: function CitationRelationshipsRoute() {
    return <RelationshipsScreen area="citations" recordNumber={citations.useParams().recordNumber} />;
  },
});

const names = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: relationshipsReadable('names'),
  path: '/names/by-number/$recordNumber/relationships',
  component: function NameRelationshipsRoute() {
    return <RelationshipsScreen area="names" recordNumber={names.useParams().recordNumber} />;
  },
});

const locations = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: relationshipsReadable('locations'),
  path: '/locations/by-number/$recordNumber/relationships',
  component: function LocationRelationshipsRoute() {
    return <RelationshipsScreen area="locations" recordNumber={locations.useParams().recordNumber} />;
  },
});

export const relationshipRoutes = [incidents, arrests, citations, names, locations] as const;
