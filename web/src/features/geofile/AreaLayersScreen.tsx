// The agency's layers of areas (roadmap 1.12, D14): its beats, its districts, and what else it counts by. Each opens to its boundaries.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { allAreaLayersQuery, type AreaLayer } from '../../api/areaLayers';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { refreshAreaLayers } from './api';
import { LayerDialog } from './LayerDialog';
import { count, kindLabel, layerState } from './versions';

export function AreaLayersScreen() {
  const canManage = hasPermission(useCurrentUser(), Permissions.adminGeofile);
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { data: layers, error } = useQuery(allAreaLayersQuery);
  const [isAdding, setIsAdding] = useState(false);

  useEffect(() => {
    document.title = 'Beats and districts — Authority Records';
  }, []);

  const columns: DataColumn<AreaLayer>[] = [
    { id: 'name', header: 'Name', cell: (l) => l.name, isRowHeader: true, phone: 'title' },
    { id: 'kind', header: 'Kind', cell: (l) => kindLabel(l.kind) },
    {
      id: 'parent',
      header: 'Within',
      cell: (l) => layers?.find((p) => p.id === l.parentLayerId)?.name ?? 'Nothing larger',
      width: 10,
    },
    {
      id: 'state',
      header: 'Boundaries',
      cell: (l) => [layerState(l), l.drafts > 0 && count(l.drafts, 'draft')].filter(Boolean).join(', '),
      width: 12,
    },
    {
      id: 'public',
      header: 'In public figures',
      cell: (l) => (l.usableInPublicOutputs ? 'May be used' : 'No'),
      width: 9,
    },
  ];

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Beats and districts"
        meta="The areas reports are counted by, and the boundaries that place an address in them"
        actions={
          canManage && (
            <Button variant="primary" onPress={() => setIsAdding(true)}>
              <Plus aria-hidden="true" />
              New layer
            </Button>
          )
        }
      />
      {error && !layers ? (
        <ProblemMessage error={error} action="Could not load the beats and districts" />
      ) : (
        <DataTable
          label="Beats and districts"
          columns={columns}
          rows={layers ?? []}
          rowKey={(l) => l.id}
          rowHref={(l) => `/app/admin/areas/${l.id}`}
          isLoading={!layers}
          empty={
            canManage
              ? 'None yet. Add a layer for your beats, then load its boundaries from a file your mapping staff can export.'
              : 'Your agency has loaded no beats or districts yet.'
          }
        />
      )}
      {isAdding && layers && (
        <LayerDialog
          layers={layers}
          onCancel={() => setIsAdding(false)}
          onRefused={() => void refreshAreaLayers(queryClient)}
          onSaved={(saved, isOpen) => {
            // Into the list first: its own page reads that, and would not find a layer the list lacks.
            queryClient.setQueryData(allAreaLayersQuery.queryKey, (all) => all && [...all, saved]);
            void refreshAreaLayers(queryClient);
            if (!isOpen) return;
            // Its boundaries come next.
            void navigate({ to: '/admin/areas/$layerId', params: { layerId: saved.id } });
          }}
        />
      )}
    </>
  );
}
