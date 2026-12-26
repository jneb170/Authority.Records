// One layer of areas (roadmap 1.12, D14 to D16 and D22): the boundaries in force first, drawn beside the list of their areas; a file loaded as a draft is
// looked at here, with the boundaries it changes, before it is put in force. What is in force is never changed or deleted: another file takes its
// place from a day on.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { allAreaLayersQuery, type AreaLayer } from '../../api/areaLayers';
import { layerLabel } from '../../api/areaText';
import { useAgencySettings } from '../../api/agency';
import { formatSize } from '../../components/attachmentForm';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { focusAfterDialog, focusIfLost } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useIsOpen } from '../../components/useIsOpen';
import { NotFoundScreen } from '../../layout/NotFoundScreen';
import { mapSettingsQuery } from '../../maps/mapSettings';
import { formatInstantDate, utcInstant } from '../../time/zonedTime';
import { formatDate, todayIn } from '../admin/dates';
import {
  activateVersion,
  areaShapesQuery,
  areaVersionsQuery,
  deleteDraft,
  refreshAreaLayers,
  type AreaFileProblem,
  type AreaVersion,
} from './api';
import { AreaList } from './AreaList';
import { BoundaryDrawing } from './BoundaryDrawing';
import { FileProblems } from './FileProblems';
import { LayerDialog } from './LayerDialog';
import { LoadBoundariesDialog } from './LoadBoundariesDialog';
import { RederiveDialog } from './RederiveDialog';
import { StreetMap } from './StreetMap';
import {
  codeChanges,
  count,
  isDraft,
  isFirst,
  kindLabel,
  replacedBy,
  reportDays,
  shownVersion,
  versionDays,
} from './versions';
import styles from './geofile.module.css';

type Open = 'change' | 'load' | 'activate' | 'delete' | 'rederive';
interface Notice {
  title: string;
  text?: string;
  /** Reports of these days have their area by other boundaries: working them out again is offered. */
  days?: { from: string; to: string };
}

const panelHeadingId = 'boundaries-heading';
const panelHeading = () => document.getElementById(panelHeadingId);

export function AreaLayerScreen({ layerId, asked }: { layerId: string; asked: string | undefined }) {
  const layers = useQuery(allAreaLayersQuery);
  const layer = layers.data?.find((l) => l.id === layerId);
  const title = layer?.name ?? 'Beats and districts';

  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  if (layers.data && !layer) return <NotFoundScreen />;
  if (layers.data && layer) return <Layer key={layer.id} layer={layer} layers={layers.data} asked={asked} />;
  return (
    <>
      <PageHeader eyebrow="Administration" title={title} />
      {layers.error ? (
        <ProblemMessage error={layers.error} action="Could not load the layer" />
      ) : (
        <p role="status">Loading…</p>
      )}
    </>
  );
}

function Layer({
  layer,
  layers,
  asked,
}: {
  layer: AreaLayer;
  layers: readonly AreaLayer[];
  asked: string | undefined;
}) {
  const canManage = hasPermission(useCurrentUser(), Permissions.adminGeofile);
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { data: settings } = useAgencySettings();
  const { data: versions, error } = useQuery(areaVersionsQuery(layer.id));
  const [open, setOpen] = useState<Open>();
  const [days, setDays] = useState<Notice['days']>();
  const [notice, setNotice] = useState<Notice>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const [sending, setSending] = useState(false);
  // What a file left out is told once, in the answer to its loading.
  const [refused, setRefused] = useState<Record<string, AreaFileProblem[]>>({});
  const isOpen = useIsOpen();
  const parent = layers.find((l) => l.id === layer.parentLayerId);
  const shown = versions && shownVersion(versions, asked);
  const inForce = versions?.find((v) => v.inForceToday);
  const drafts = versions?.filter((v) => isDraft(v) && v.id !== shown?.id) ?? [];

  const refresh = () => refreshAreaLayers(queryClient);
  const show = (version: string | undefined) =>
    navigate({ to: '/admin/areas/$layerId', params: { layerId: layer.id }, search: version ? { version } : {} });
  const say = (said: Notice | undefined) => {
    setProblem(undefined);
    setNotice(said);
  };
  const askToRederive = (forDays?: Notice['days']) => {
    setDays(forDays);
    setOpen('rederive');
  };

  const activate = async (draft: AreaVersion) => {
    setOpen(undefined);
    if (sending) return;
    setSending(true);
    say(undefined);
    try {
      const active = await activateVersion(layer.id, draft.id, versions && replacedBy(draft, versions)?.id);
      const waiting = active.reportsToRederive ?? 0;
      const today = todayIn(settings?.timeZoneId ?? 'America/Chicago');
      if (isOpen.current) {
        const said: Notice = {
          title: active.inForceToday ? 'In force now' : `They take over on ${formatDate(active.effectiveOn)}`,
        };
        if (waiting > 0) {
          said.text = `${count(waiting, 'report')} of ${waiting === 1 ? 'those days has its' : 'those days have their'} area by earlier boundaries, and ${waiting === 1 ? 'keeps' : 'keep'} it unless you have the areas worked out again.`;
          said.days = reportDays(active, versions ?? [], today);
        }
        say(said);
        focusIfLost(panelHeading);
      }
    } catch (e) {
      setProblem({ error: e, action: 'Could not put the boundaries in force' });
    } finally {
      setSending(false);
      void refresh();
    }
  };

  const remove = async (draft: AreaVersion) => {
    setOpen(undefined);
    if (sending) return;
    setSending(true);
    say(undefined);
    try {
      await deleteDraft(layer.id, draft.id);
      await refresh();
      if (!isOpen.current) return;
      say({ title: 'The draft was deleted' });
      await show(undefined);
      focusIfLost(panelHeading);
    } catch (e) {
      setProblem({ error: e, action: 'Could not delete the draft' });
      void refresh();
    } finally {
      setSending(false);
    }
  };

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/admin/areas">Beats and districts</Link>
          </li>
          <li aria-current="page">{layer.name}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow={kindLabel(layer.kind)}
        title={layer.name}
        meta={[
          parent && `Within ${parent.name}`,
          layer.usableInPublicOutputs ? 'May be used in public figures' : 'Not used in public figures',
        ]
          .filter(Boolean)
          .join(' · ')}
        actions={
          canManage && (
            <>
              <Button onPress={() => setOpen('change')}>Change layer</Button>
              {inForce && <Button onPress={() => askToRederive()}>Work out reports again</Button>}
              <Button variant={shown && isDraft(shown) ? 'secondary' : 'primary'} onPress={() => setOpen('load')}>
                Load boundaries
              </Button>
            </>
          )
        }
      />
      <div className={styles.notices}>
        {problem && <ProblemMessage error={problem.error} action={problem.action} />}
        {notice && (
          <StatusMessage
            kind="success"
            title={notice.title}
            actions={
              notice.days && <Button onPress={() => askToRederive(notice.days)}>Work out their areas again</Button>
            }
          >
            {notice.text}
          </StatusMessage>
        )}
        {drafts.length > 0 && canManage && (
          <StatusMessage
            kind="info"
            title={drafts.length === 1 ? 'A draft is waiting' : `${drafts.length} drafts are waiting`}
          >
            {drafts.map((d, i) => (
              <span key={d.id}>
                {i > 0 && ', '}
                <Link to="/admin/areas/$layerId" params={{ layerId: layer.id }} search={{ version: d.id }}>
                  {d.fileName}, from {formatDate(d.effectiveOn)}
                </Link>
              </span>
            ))}
          </StatusMessage>
        )}
      </div>
      {error && !versions ? (
        <ProblemMessage error={error} action="Could not load the boundaries" />
      ) : !versions ? (
        <p role="status">Loading the boundaries…</p>
      ) : shown ? (
        <Boundaries
          key={shown.id}
          layer={layer}
          parent={parent}
          version={shown}
          inForce={inForce?.id === shown.id ? undefined : inForce}
          refused={refused[shown.id] ?? []}
          timeZone={settings?.timeZoneId}
          actions={
            canManage &&
            isDraft(shown) && (
              <>
                <Button variant="quiet" isDisabled={sending} onPress={() => setOpen('delete')}>
                  Delete draft
                </Button>
                <Button variant="primary" isDisabled={sending} onPress={() => setOpen('activate')}>
                  Put in force
                </Button>
              </>
            )
          }
        />
      ) : (
        <section className={styles.panel}>
          <h2 id={panelHeadingId} tabIndex={-1}>
            No boundaries yet
          </h2>
          <p>
            {canManage
              ? 'Load a file from your mapping software (GeoJSON), or a table of address ranges (CSV). You see the areas here first; nothing changes until you put them in force.'
              : 'Your agency has not loaded these boundaries yet.'}
          </p>
        </section>
      )}
      {versions && versions.length > 1 && (
        <section aria-labelledby="all-versions" className={styles.versions}>
          <h2 id="all-versions">All boundaries loaded</h2>
          <VersionTable layer={layer} versions={versions} timeZone={settings?.timeZoneId} />
        </section>
      )}

      {open === 'change' && (
        <LayerDialog
          layer={layer}
          layers={layers}
          onCancel={() => setOpen(undefined)}
          onRefused={() => void refresh()}
          onSaved={(saved, stillOpen) => {
            // At once, so that the window opened again starts from what was just saved.
            queryClient.setQueryData(allAreaLayersQuery.queryKey, (all) =>
              all?.map((l) => (l.id === saved.id ? saved : l)),
            );
            void refresh();
            if (stillOpen) setOpen(undefined);
          }}
        />
      )}
      {open === 'load' && (
        <LoadBoundariesDialog
          layer={layer}
          parent={parent}
          onCancel={() => setOpen(undefined)}
          onRefused={() => void refresh()}
          onLoaded={({ version, refused: left }, stillOpen) => {
            setRefused((all) => ({ ...all, [version.id]: left }));
            void refresh().then(() => {
              if (!stillOpen) return;
              setOpen(undefined);
              say({
                title: 'Loaded as a draft',
                text: 'Look it over, then put it in force. Until then nothing changes.',
              });
              void show(version.id);
              focusAfterDialog(panelHeading);
            });
          }}
        />
      )}
      {open === 'rederive' && (
        <RederiveDialog
          layer={layer}
          days={days}
          onCancel={() => setOpen(undefined)}
          onAsked={(reports) => {
            setOpen(undefined);
            say(
              reports > 0
                ? {
                    title: `The areas of ${count(reports, 'report')} are being worked out again`,
                    text: 'It takes a few minutes. Until it is done, nothing can be prepared for the public by these areas.',
                  }
                : {
                    title: 'The areas of the reports of those days are being worked out again',
                    text: 'You can see none of them, or there are none. Until it is done, nothing can be prepared for the public by these areas.',
                  },
            );
          }}
        />
      )}
      {shown && (
        <ConfirmDialog
          isOpen={open === 'activate'}
          title={`Put these boundaries in force from ${formatDate(shown.effectiveOn)}?`}
          confirmLabel="Put in force"
          confirmVariant="primary"
          announceBody
          onCancel={() => setOpen(undefined)}
          onConfirm={() => void activate(shown)}
        >
          <ActivationText version={shown} versions={versions ?? []} />
        </ConfirmDialog>
      )}
      {shown && (
        <ConfirmDialog
          isOpen={open === 'delete'}
          title="Delete this draft?"
          confirmLabel="Delete draft"
          onCancel={() => setOpen(undefined)}
          onConfirm={() => void remove(shown)}
        >
          <p>{shown.fileName} was never in force, so no report changes. You can load the file again.</p>
        </ConfirmDialog>
      )}
    </>
  );
}

function ActivationText({ version, versions }: { version: AreaVersion; versions: readonly AreaVersion[] }) {
  const same = replacedBy(version, versions);
  return (
    <div className={styles.question}>
      <p>
        {same
          ? `They take the place of ${same.fileName}, which was put in force from the same day.`
          : `Reports of ${formatDate(version.effectiveOn)} and later get their area from them, until other boundaries take over.`}{' '}
        {isFirst(version, versions) &&
          'No boundaries apply from an earlier day, so older reports get their area from them too. '}
        Reports that already have an area keep it until you have it worked out again.
      </p>
      <p>This cannot be undone. To put a mistake right, load another file for the same day.</p>
    </div>
  );
}

function Boundaries({
  layer,
  parent,
  version,
  inForce,
  refused,
  timeZone,
  actions,
}: {
  layer: AreaLayer;
  parent: AreaLayer | undefined;
  version: AreaVersion;
  /** The boundaries in force today, when these are others. */
  inForce: AreaVersion | undefined;
  refused: readonly AreaFileProblem[];
  timeZone: string | undefined;
  actions: React.ReactNode;
}) {
  const draft = isDraft(version);
  const { data: areas, error } = useQuery(areaShapesQuery(layer.id, version.id));
  const { data: before } = useQuery(areaShapesQuery(layer.id, draft ? inForce?.id : undefined));
  const { data: maps } = useQuery(mapSettingsQuery);
  const [chosen, setChosen] = useState<string>();
  const [onStreets, setOnStreets] = useState(false);
  const hasShapes = areas?.some((a) => a.geometry) ?? false;
  const changes = draft && areas && before ? codeChanges(areas, before) : undefined;
  const label = `${version.areaCount === 1 ? 'Drawing of 1 area' : `Drawing of ${version.areaCount} areas`}, listed beside it`;
  const on = (utc: string) => (timeZone ? formatInstantDate(utcInstant(utc), timeZone) : '');
  const by = (what: string, utc: string, who: string | null) =>
    [what, on(utc), who && `by ${who}`].filter(Boolean).join(' ');

  return (
    <section aria-labelledby={panelHeadingId} className={styles.panel}>
      <div className={styles.panelHeader}>
        <div>
          <h2 id={panelHeadingId} tabIndex={-1}>
            {versionDays(version)}
          </h2>
          <p className={styles.note}>
            {[
              count(version.areaCount, 'area'),
              version.addressRangeCount > 0 && count(version.addressRangeCount, 'address range'),
              `${version.fileName}, ${formatSize(version.fileBytes)}`,
              by('Loaded', version.loadedAtUtc, version.loadedBy),
              version.activatedAtUtc && by('Put in force', version.activatedAtUtc, version.activatedBy),
            ]
              .filter(Boolean)
              .join(' · ')}
          </p>
        </div>
        {actions && <div className={styles.actions}>{actions}</div>}
      </div>
      {version.farFromAgency && (
        <StatusMessage kind="warning" title="These areas are far from your agency">
          They lie more than 100 km from where the agency&rsquo;s maps start. The file may be for another place, or have
          latitude and longitude the wrong way round.
        </StatusMessage>
      )}
      {version.refusedCount > 0 && (
        <StatusMessage
          kind="warning"
          title={
            version.format === 'AddressRanges'
              ? `${count(version.refusedCount, 'line')} of the file ${version.refusedCount === 1 ? 'was' : 'were'} left out`
              : `${count(version.refusedCount, 'shape')} of the file ${version.refusedCount === 1 ? 'was' : 'were'} left out`
          }
        >
          {refused.length > 0 ? (
            <FileProblems problems={refused} total={version.refusedCount} format={version.format} />
          ) : (
            draft && 'Load the file again to see which.'
          )}
        </StatusMessage>
      )}
      {changes && (changes.added.length > 0 || changes.gone.length > 0) && (
        <p>
          Compared with the boundaries in force:{' '}
          {[
            changes.added.length > 0 && `new ${someCodes(changes.added)}`,
            changes.gone.length > 0 && `no longer there ${someCodes(changes.gone)}`,
          ]
            .filter(Boolean)
            .join('; ')}
          .
        </p>
      )}
      {error && !areas ? (
        <ProblemMessage error={error} action="Could not load the areas" />
      ) : !areas ? (
        <p role="status">Loading the areas…</p>
      ) : (
        <div className={hasShapes ? styles.columns : undefined}>
          {hasShapes && (
            <div>
              {onStreets && maps?.mapsApiKey ? (
                <StreetMap apiKey={maps.mapsApiKey} areas={areas} chosen={chosen} label={label} />
              ) : (
                <BoundaryDrawing areas={areas} before={before} chosen={chosen} label={label} />
              )}
              {maps?.mapsApiKey && (
                <Button variant="quiet" onPress={() => setOnStreets((was) => !was)}>
                  {onStreets ? 'Show the drawing' : 'Show on the street map'}
                </Button>
              )}
            </div>
          )}
          <AreaList
            areas={areas}
            label={layerLabel(layer.kind, layer.name, [])}
            parentLabel={parent && layerLabel(parent.kind, parent.name, [])}
            chosen={chosen}
            onChoose={hasShapes ? setChosen : undefined}
          />
        </div>
      )}
    </section>
  );
}

const mostCodes = 12;
const someCodes = (codes: readonly string[]) =>
  codes.length > mostCodes
    ? `${codes.slice(0, mostCodes).join(', ')} and ${codes.length - mostCodes} more`
    : codes.join(', ');

function VersionTable({
  layer,
  versions,
  timeZone,
}: {
  layer: AreaLayer;
  versions: readonly AreaVersion[];
  timeZone: string | undefined;
}) {
  const columns: DataColumn<AreaVersion>[] = [
    { id: 'days', header: 'In force', cell: versionDays, isRowHeader: true, phone: 'title', width: 20 },
    { id: 'areas', header: 'Areas', cell: (v) => v.areaCount.toLocaleString('en-US'), align: 'end' },
    { id: 'file', header: 'File', cell: (v) => v.fileName, width: 12 },
    {
      id: 'loaded',
      header: 'Loaded',
      cell: (v) =>
        [timeZone && formatInstantDate(utcInstant(v.loadedAtUtc), timeZone), v.loadedBy].filter(Boolean).join(', '),
      width: 14,
    },
  ];
  return (
    <DataTable
      label="All boundaries loaded"
      columns={columns}
      rows={[...versions]}
      rowKey={(v) => v.id}
      rowHref={(v) => `/app/admin/areas/${layer.id}?version=${v.id}`}
    />
  );
}
