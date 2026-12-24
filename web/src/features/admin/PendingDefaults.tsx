// What the default of a changed role gained since the role was last saved (roadmap 1.3R PR 6, R9): offered, never given by
// itself. Which of them the editor may accept, and why not, is the server's word.
import { Check } from 'lucide-react';
import { Button } from '../../components/Button';
import type { AgencyRole, PermissionEntry } from './api';
import { listOf } from './ModulesScreen';
import { scopeName, withPendingNeeds } from './roleEditor';
import { describe } from './roleWords';
import styles from './roles.module.css';

export function PendingDefaults({
  role,
  catalog,
  isBusy,
  onAccept,
}: {
  role: AgencyRole;
  catalog: readonly PermissionEntry[];
  isBusy: boolean;
  onAccept: (permissions: string[]) => void;
}) {
  if (role.pending.length === 0) return null;
  const quoted = (permissions: readonly string[]) => listOf(permissions.map((p) => `“${describe(catalog, p)}”`));
  const mine = role.pending.filter((p) => p.canAccept).map((p) => p.permission);
  return (
    <section aria-labelledby="role-pending" className={styles.panel}>
      <div className={styles.panelHead}>
        <h2 id="role-pending">New in the default</h2>
        {mine.length > 1 && (
          <Button isDisabled={isBusy} onPress={() => onAccept(mine)}>
            <Check aria-hidden="true" />
            {mine.length === role.pending.length ? 'Accept all' : `Accept the ${mine.length} you can`}
          </Button>
        )}
      </div>
      <p className={styles.note}>
        An update gave these to the standard role. This role keeps a list of its own, so it does not get them until
        somebody accepts them.
        Any other change to its permissions takes them off this list.
      </p>
      <ul className={styles.list}>
        {role.pending.map((p) => {
          const together = withPendingNeeds(role.pending, p.permission).slice(1);
          return (
            <li key={p.permission} className={styles.pending}>
              <div>
                {describe(catalog, p.permission)} <code className={styles.code}>{p.permission}</code>
                <span className={styles.reach}>{scopeName(p.scope)}</span>
              </div>
              {p.canAccept ? (
                <>
                  {together.length > 0 && <p className={styles.note}>Accepted together with {quoted(together)}.</p>}
                  {p.withoutHolding && (
                    <p className={styles.note}>
                      You do not hold it yourself, or not as widely. You may accept it as the default’s own, and the audit log
                      will say so.
                    </p>
                  )}
                  <Button isDisabled={isBusy} onPress={() => onAccept([p.permission, ...together])}>
                    Accept <span className="sr-only">“{describe(catalog, p.permission)}”</span>
                  </Button>
                </>
              ) : (
                <p className={styles.note}>You cannot accept it. {p.refusal}</p>
              )}
            </li>
          );
        })}
      </ul>
    </section>
  );
}
