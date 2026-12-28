// What the user's home page shows (Documents/specs/web-home.md, "The page by the person's job"): their own choice over what
// their roles and agency give them, for each kind of work they may open, the buttons that start a record and the agency's
// numbers. It only arranges the page: a choice here opens no queue, and one for work the user may not open is not offered.
import { useState } from 'react';
import { Lock } from 'lucide-react';
import { mySetting, type MySettings } from '../../api/mySettings';
import { useSaveMySettings } from '../../api/useSaveMySettings';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { SelectField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { homeLayout, homeSettingKeys, mayOpen, mayWrite, type HomeLayout, type WorkArea } from '../home/layout';
import styles from './mySettings.module.css';

/** The option for no choice of their own; no value of these settings is spelt so. */
const none = '-';

interface Row {
  key: string;
  label: string;
  /** What the page shows of it, as the setting's value, in a layout. */
  of: (layout: HomeLayout) => string;
  /** The values a person chooses among; "Automatic" is theirs by choosing nothing. */
  options: { id: string; label: string }[];
}

const shownOrNot = [
  { id: 'Shown', label: 'Shown' },
  { id: 'Hidden', label: 'Not shown' },
];

const work = (area: WorkArea, label: string): Row => ({
  key: homeSettingKeys[area],
  label,
  of: (layout) => (layout.areas.includes(area) ? 'Shown' : 'Hidden'),
  options: shownOrNot,
});

const newButtons: Row = {
  key: homeSettingKeys.newButtons,
  label: 'New buttons',
  of: (layout) => ({ first: 'First', lower: 'Lower', none: 'Hidden' })[layout.newButtons],
  options: [
    { id: 'First', label: 'First on the page' },
    { id: 'Lower', label: 'Under what is waiting' },
    { id: 'Hidden', label: 'Not shown' },
  ],
};

const numbers: Row = {
  key: homeSettingKeys.numbers,
  label: 'The agency’s numbers',
  of: (layout) => ({ full: 'Full', brief: 'Brief', none: 'Hidden' })[layout.numbers],
  options: [
    { id: 'Full', label: 'In full, with the charts' },
    { id: 'Brief', label: 'Three counts' },
    { id: 'Hidden', label: 'Not shown' },
  ],
};

export function HomeSection({ mine }: { mine: MySettings }) {
  const user = useCurrentUser();
  const can = (p: string) => hasPermission(user, p);
  const [notice, setNotice] = useState('');
  const save = useSaveMySettings({ onSaved: () => setNotice('Your home page is saved.') });
  const rows = [
    ...(mayOpen('review', can) ? [work('review', 'Reports and arrests to review')] : []),
    ...(mayOpen('cases', can) ? [work('cases', 'Case queues')] : []),
    ...(mayOpen('records', can) ? [work('records', 'Records queues')] : []),
    ...(mayWrite(can) ? [newButtons] : []),
    ...(can(Permissions.reportsRun) ? [numbers] : []),
  ].filter((row) => mySetting(mine, row.key));
  if (rows.length === 0) return null;
  // The one on its way, until it is saved or refused.
  const pending = save.isPending ? save.variables[0] : undefined;
  return (
    <section aria-labelledby="my-home" className={styles.section}>
      <h2 id="my-home">Home page</h2>
      <p className={styles.note}>
        What your home page shows. It only arranges the page: work you leave off is one press away at the foot of the
        page, and your own work, your notifications and anything returned to you always show.
      </p>
      <div className={`${styles.row} ${styles.home}`}>
        {rows.map((row) => (
          <Choice
            key={row.key}
            row={row}
            mine={mine}
            roles={user.roles}
            can={can}
            pending={pending?.key === row.key ? (pending.value ?? none) : undefined}
            onChoose={(value) => {
              setNotice('');
              save.mutate([{ key: row.key, value }]);
            }}
          />
        ))}
        <p role="status" className={styles.notice}>
          {notice}
        </p>
        {save.error && (
          <div className={styles.wide}>
            <ProblemMessage error={save.error} action="Could not save your home page" />
          </div>
        )}
      </div>
    </section>
  );
}

function Choice({
  row,
  mine,
  roles,
  can,
  pending,
  onChoose,
}: {
  row: Row;
  mine: MySettings;
  roles: readonly string[];
  can: (permission: string) => boolean;
  /** The choice being saved, when it is this one. */
  pending: string | undefined;
  onChoose: (value: string | null) => void;
}) {
  const setting = mySetting(mine, row.key);
  if (!setting) return null;
  const { ownValue, lockedBy } = setting;
  const labelOf = (id: string) => row.options.find((o) => o.id === id)?.label ?? 'By my roles';
  // What the page shows of it with no choice of the user's own: their roles' and agency's, with the rest of the page as it is.
  const given = labelOf(
    row.of(
      homeLayout(roles, can, {
        ...mine,
        settings: mine.settings.map((s) => (s.key === row.key ? { ...s, value: s.inheritedValue } : s)),
      }),
    ),
  );
  if (lockedBy)
    return (
      <div className={styles.locked}>
        <span>
          {row.label}: {given}.
        </span>
        <span className={styles.lock}>
          <Lock aria-hidden="true" />
          Locked by your {lockedBy === 'Region' ? 'region' : 'agency'}
        </span>
      </div>
    );
  const shown = pending ?? ownValue ?? none;
  return (
    <SelectField
      label={row.label}
      options={[
        { id: none, label: `What my agency gives me: ${given}` },
        // "Automatic" chosen for themselves (over a role's value) is kept and shown; choosing nothing is the usual way to it.
        ...(ownValue === 'Automatic' ? [{ id: 'Automatic', label: 'By my roles' }] : []),
        ...row.options,
      ]}
      selectedKey={shown}
      isDisabled={!mine.canSave}
      onSelectionChange={(id) => {
        if (id !== shown) onChoose(id === none ? null : id);
      }}
    />
  );
}
