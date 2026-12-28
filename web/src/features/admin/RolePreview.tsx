// What somebody with the role can see and do (roadmap 1.3R PR 6, R7), asked again as the grants are edited. Every sentence about
// a permission, its reach, a module or a conflict is the server's: nothing here works out what a grant does.
import { useMemo, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle } from 'lucide-react';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useDebounced } from '../../components/useDebounced';
import {
  rolePreviewQuery,
  type AgencyRole,
  type PermissionEntry,
  type RoleGrant,
  type RolePreview as Preview,
} from './api';
import { listOf } from './ModulesScreen';
import { scopeName } from './roleEditor';
import { describe } from './roleWords';
import styles from './roles.module.css';

/** Each preview is a line of the audit log, so one is asked for once the ticking pauses. */
const settleMs = 600;

export function RolePreview({
  role,
  grants,
  catalog,
}: {
  role: AgencyRole;
  /** The grants not yet saved; null shows the role as it is saved. */
  grants: RoleGrant[] | null;
  catalog: readonly PermissionEntry[];
}) {
  const asked = useDebounced(
    useMemo(() => ({ version: role.version, grants }), [role.version, grants]),
    settleMs,
  );
  const { data, error } = useQuery(rolePreviewQuery(role.name, asked.version, asked.grants));
  // The last answer stays while the next is worked out, with what it was about: what the editor may not give is true of changes
  // not saved, and says nothing of the role as saved.
  const unsaved = asked.grants !== null;
  const [shown, setShown] = useState<{ preview: Preview; unsaved: boolean }>();
  if (data && (shown?.preview !== data || shown.unsaved !== unsaved)) setShown({ preview: data, unsaved });
  const behind = data === undefined || asked.grants !== grants || asked.version !== role.version;

  return (
    <section aria-labelledby="role-preview" aria-busy={behind} className={styles.panel}>
      <div className={styles.panelHead}>
        <h2 id="role-preview">What this role lets somebody do</h2>
        {shown && behind && !error && <span className={styles.count}>Updating…</span>}
      </div>
      {error ? (
        <ProblemMessage error={error} action="Could not work out what the role does" />
      ) : shown ? (
        <PreviewBody preview={shown.preview} catalog={catalog} unsaved={shown.unsaved} />
      ) : (
        <p role="status">Working out what the role does…</p>
      )}
    </section>
  );
}

function PreviewBody({
  preview,
  catalog,
  unsaved,
}: {
  preview: Preview;
  catalog: readonly PermissionEntry[];
  unsaved: boolean;
}) {
  const quoted = (permissions: readonly string[]) => listOf(permissions.map((p) => `“${describe(catalog, p)}”`));
  return (
    <>
      <p className={styles.note}>
        {unsaved ? 'With the changes not saved yet. ' : ''}
        For somebody who holds this role and no other.
        {preview.organizationScope === 'AgencyWide' &&
          ' This agency does not organize access by unit, so a unit’s or a division’s records are the whole agency’s.'}
      </p>
      {unsaved && preview.cannotGrant.length > 0 && (
        <Warning title="You cannot save this: you may give only what you hold yourself">
          {preview.cannotGrant.map((c) => (
            <li key={c.permission}>
              {describe(catalog, c.permission)}
              {c.youHold != null && `: you hold it for ${scopeName(c.youHold).toLowerCase()} only`}
            </li>
          ))}
        </Warning>
      )}
      {preview.requirementsMissing.length > 0 && (
        <Warning title="These work only together with something the role does not have">
          {preview.requirementsMissing.map((m) => (
            <li key={m.permission}>
              {describe(catalog, m.permission)}: needs {quoted(m.needs)}
            </li>
          ))}
        </Warning>
      )}
      {preview.separation.length > 0 && (
        <Warning title="Duties the agency keeps apart">
          {preview.separation.map((s) => (
            <li key={s.rule}>
              {s.title}. {s.text}
            </li>
          ))}
        </Warning>
      )}
      {preview.restricted.length > 0 && (
        <Warning title="Restricted access">
          {preview.restricted.map((r) => (
            <li key={r.permission}>
              {describe(catalog, r.permission)}
              <span className={styles.reach}>{r.text}</span>
            </li>
          ))}
        </Warning>
      )}
      {preview.modules.length === 0 ? (
        <p>Nothing: this role holds no permission.</p>
      ) : (
        preview.modules.map((m) => (
          <div key={m.module}>
            <h3>{m.name}</h3>
            {m.note && <Caution>{m.note}</Caution>}
            <ul className={styles.bullets}>
              {m.lines.map((line) => (
                <li key={line.permission}>
                  {line.text}
                  <span className={styles.reach}>{line.scopeText}</span>
                  {/* A retired role's every line would say the same, as the screen does already; so would a module's switched off. */}
                  {line.notHeldBecause && !preview.isRetired && line.notHeldBecause !== m.note && (
                    <Caution>{line.notHeldBecause}</Caution>
                  )}
                  {line.note && <Caution>{line.note}</Caution>}
                </li>
              ))}
            </ul>
          </div>
        ))
      )}
    </>
  );
}

const Caution = ({ children }: { children: string }) => (
  <span className={styles.caution}>
    <AlertTriangle aria-hidden="true" />
    <span>{children}</span>
  </span>
);

function Warning({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className={styles.warning}>
      <p>
        <strong>{title}</strong>
      </p>
      <ul className={styles.bullets}>{children}</ul>
    </div>
  );
}
