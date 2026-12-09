// The agency's units (roadmap 1.3R, PR 2; R19, R23): the structure as a tree of nested lists, each unit a link that selects
// it (the URL's `unit`, so a unit can be bookmarked and Back restores the last one), inactive units kept and marked; a
// new unit; the selected unit's panel (UnitPanel); and the unit-scope readiness panel (R25). For holders of admin.org,
// who keep the structure; the route already answers "Page not found" to anyone else. The server is the authority.
import { useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { adminKeys, unitsQuery, type OrgUnit } from './api';
import { UnitDialog } from './UnitDialog';
import { UnitPanel } from './UnitPanel';
import { UnitScopeReadiness } from './UnitScopeReadiness';
import { describeUnit, unitTree, type UnitNode } from './unitTree';
import styles from './admin.module.css';

export function UnitsScreen({ selected }: { selected: string | undefined }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const canManage = hasPermission(user, Permissions.adminOrg);
  const { data: units, error } = useQuery({ ...unitsQuery, enabled: canManage });
  const [creating, setCreating] = useState(false);
  const [notice, setNotice] = useState<string>();

  useEffect(() => {
    document.title = 'Units — Authority Records';
  }, []);

  const tree = useMemo(() => (units ? unitTree(units) : []), [units]);
  const current = units?.find((u) => u.id === selected);
  // The members and the people's primary units follow the structure: a change reads them again with the units.
  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: adminKeys.units }),
      queryClient.invalidateQueries({ queryKey: adminKeys.personnel }),
    ]);
  const changed = async (message: string) => {
    await refresh();
    setNotice(message);
  };
  const inactive = units?.filter((u) => !u.isActive).length ?? 0;

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Units"
        meta={
          units &&
          `${units.length === 1 ? '1 unit' : `${units.length.toLocaleString('en-US')} units`}${
            inactive ? `, ${inactive.toLocaleString('en-US')} inactive` : ''
          }`
        }
        actions={
          canManage && (
            <Button variant="primary" onPress={() => setCreating(true)}>
              <Plus aria-hidden="true" />
              New unit
            </Button>
          )
        }
      />
      <p className={styles.note}>
        The agency's bureaus, divisions, units and squads, as a tree. A record is owned by its author's primary unit, and
        a permission held at unit or division scope follows the tree once the agency organises access by unit.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage the agency's structure.</p>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the units" />
      ) : !units ? (
        <p role="status">Loading the units…</p>
      ) : (
        <>
          <div className={styles.columns}>
            <section className={styles.treePanel} aria-labelledby="units-tree-heading">
              <h2 id="units-tree-heading">Structure</h2>
              {units.length === 0 ? (
                <p className={styles.note}>The agency has no units yet. Add the first with New unit.</p>
              ) : (
                <UnitList nodes={tree} selected={selected} label="Units" />
              )}
            </section>
            {current ? (
              <UnitPanel
                key={current.id}
                unit={current}
                units={units}
                onChanged={changed}
                onStarted={() => setNotice(undefined)}
                onRefused={() => void refresh()}
              />
            ) : (
              <section className={styles.panel} aria-labelledby="units-panel-heading">
                <h2 id="units-panel-heading" className={styles.panelTitle}>
                  {selected ? 'Unit not found' : 'No unit chosen'}
                </h2>
                <p className={styles.note}>
                  {selected
                    ? "That unit is not in the agency's structure. Choose one from the tree."
                    : 'Choose a unit in the tree to change it, move it or see who is assigned to it.'}
                </p>
              </section>
            )}
          </div>
          <UnitScopeReadiness />
        </>
      )}
      {creating && units && (
        <UnitDialog
          mode={{ kind: 'create', parentId: current?.isActive ? current.id : undefined }}
          units={units}
          onCancel={() => setCreating(false)}
          onStarted={() => setNotice(undefined)}
          onSaved={async (id, name) => {
            setCreating(false);
            await changed(`${name} is added.`);
            await navigate({ to: '/admin/units', search: { unit: id } });
          }}
        />
      )}
    </>
  );
}

/** One level of the tree: a list of units, each with the units beneath it as a nested list. */
function UnitList({ nodes, selected, label }: { nodes: UnitNode[]; selected: string | undefined; label?: string }) {
  return (
    <ul className={label ? styles.tree : styles.subtree} aria-label={label}>
      {nodes.map((node) => (
        <UnitItem key={node.unit.id} node={node} selected={selected} />
      ))}
    </ul>
  );
}

function UnitItem({ node, selected }: { node: UnitNode; selected: string | undefined }) {
  const u = node.unit;
  const isSelected = u.id === selected;
  return (
    <li>
      <div className={isSelected ? `${styles.treeRow} ${styles.treeRowSelected}` : styles.treeRow}>
        <Link
          to="/admin/units"
          search={{ unit: u.id }}
          aria-current={isSelected ? 'page' : undefined}
          className={u.isActive ? styles.treeLink : `${styles.treeLink} ${styles.inactive}`}
        >
          {u.name}
        </Link>
        <span className={styles.treeMeta}>{unitMeta(u)}</span>
      </div>
      {node.children.length > 0 && <UnitList nodes={node.children} selected={selected} />}
    </li>
  );
}

/** "Bureau (division) · PAT · Inactive · Sensitive by default": what the tree says beside a unit's name, in words. */
export function unitMeta(u: OrgUnit): string {
  return [describeUnit(u), u.code, u.isActive ? undefined : 'Inactive', u.defaultRestriction && `${u.defaultRestriction} by default`]
    .filter(Boolean)
    .join(' · ');
}
