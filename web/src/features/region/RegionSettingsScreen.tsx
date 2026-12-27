// The region's settings (roadmap 3.11, PR 6, D30): what every agency of the region starts from, what is locked, and which
// agency uses what. For a jurisdiction administrator (jurisdiction.settings; routes.tsx answers "Page not found" to anyone
// else), who may work in no agency at all: nothing here reads an agency's settings. An agency's own value is never shown,
// only that it has one. Nothing says who changed a value or when: a value copied from the old settings carries the
// upgrade's time and no name, and the audit log has the real change.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Lock, Pencil, RotateCcw } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { regionSettingsQuery, type RegionSetting } from './api';
import { loadReview, RegionSettingDialog, type Review } from './RegionSettingDialog';
import { agencyGroups, agencySummary, byArea, lockName, shown } from './regionSettings';
import styles from './region.module.css';
import { Dd } from '../../components/Value';

const changeButtonId = (key: string) => `change-${key}`;

export function RegionSettingsScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data, error, dataUpdatedAt } = useQuery(regionSettingsQuery);
  const [open, setOpen] = useState<{ setting: RegionSetting; reset?: Review }>();
  const [notice, setNotice] = useState<string>();
  // When the list was last read, if the read after a save failed: it is out of date until it is read again.
  const [staleSince, setStaleSince] = useState<number>();
  // A reset that could not be checked, told on its own card: the page is long.
  const [problem, setProblem] = useState<{ key: string; error: unknown }>();
  const [busy, setBusy] = useState<string>();

  useEffect(() => {
    document.title = 'Region settings — Authority Records';
  }, []);

  const started = () => {
    setNotice(undefined);
    setProblem(undefined);
  };
  const askReset = async (setting: RegionSetting) => {
    started();
    setBusy(setting.key);
    try {
      setOpen({ setting, reset: await loadReview(queryClient, setting, { value: null, locked: false }) });
    } catch (e) {
      setProblem({ key: setting.key, error: e });
    } finally {
      setBusy(undefined);
    }
  };

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Region settings"
        meta="What every agency of your region starts from"
      />
      <p className={styles.note}>
        An agency uses the region&rsquo;s value until it sets its own. A lock keeps agencies&rsquo; own values out of
        use without deleting them. An agency&rsquo;s administrator sees the region&rsquo;s value and lock beside each
        setting the agency can set, on Agency Settings, or on Hotkey Settings for the keyboard shortcuts. Any other
        setting on Agency Settings is the agency&rsquo;s own to decide.
        {hasPermission(user, Permissions.adminConfig) && (
          <>
            {' '}
            The Google Maps key, which the region shares too, is under{' '}
            <a href="/admin/location-settings">Location settings</a>.
          </>
        )}
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {/* A later read that fails leaves the list as it is, and is told where it was asked for: a review's in its dialog or on
          its card, and the one after a save here, because the list below then still shows what was there before. */}
      {data && staleSince === dataUpdatedAt && (
        <StatusMessage kind="warning" title="The list below could not be read again">
          <p>It still shows what the region had before. Reload the page to see the change.</p>
        </StatusMessage>
      )}
      {!data ? (
        error ? (
          <ProblemMessage error={error} action="Could not load the region's settings" />
        ) : (
          <p role="status">Loading the region&rsquo;s settings…</p>
        )
      ) : (
        byArea(data).map(({ area, settings }) => (
          <section key={area} className={styles.area} aria-label={area}>
            <h2>{area}</h2>
            <ul className={styles.cards}>
              {settings.map((s) => (
                <SettingCard
                  key={s.key}
                  setting={s}
                  isChecking={busy === s.key}
                  isWaiting={busy !== undefined && busy !== s.key}
                  problem={problem?.key === s.key ? problem.error : undefined}
                  onDismissProblem={() => setProblem(undefined)}
                  onChange={() => {
                    started();
                    setOpen({ setting: s });
                  }}
                  onReset={() => void askReset(s)}
                />
              ))}
            </ul>
          </section>
        ))
      )}
      {open && (
        <RegionSettingDialog
          setting={open.setting}
          reset={open.reset}
          onClose={() => setOpen(undefined)}
          onSaved={(message) => {
            setOpen(undefined);
            setNotice(message);
            const list = queryClient.getQueryState(regionSettingsQuery.queryKey);
            setStaleSince(list?.status === 'error' ? list.dataUpdatedAt : undefined);
            // The Reset button goes with the region's value, so the focus goes to the button that stays.
            focusAfterDialog(() => document.getElementById(changeButtonId(open.setting.key)));
          }}
        />
      )}
    </>
  );
}

function SettingCard({
  setting: s,
  isChecking,
  isWaiting,
  problem,
  onDismissProblem,
  onChange,
  onReset,
}: {
  setting: RegionSetting;
  isChecking: boolean;
  isWaiting: boolean;
  problem: unknown;
  onDismissProblem: () => void;
  onChange: () => void;
  onReset: () => void;
}) {
  return (
    <li className={styles.card}>
      <div className={styles.cardHead}>
        <h3>{s.title}</h3>
        {s.locked && (
          <span className={styles.lock}>
            <Lock aria-hidden="true" />
            {lockName(s)}
          </span>
        )}
      </div>
      <p className={styles.text}>{s.description}</p>
      {s.legalBasis && <p className={styles.text}>{s.legalBasis}</p>}
      <dl className={styles.facts}>
        <dt>Region&rsquo;s value</dt>
        <Dd>{shown(s, s.value)}</Dd>
        <dt>Default</dt>
        <Dd>{shown(s, s.defaultValue)}</Dd>
      </dl>
      {s.problem && (
        <p className={styles.text}>
          This value is from before the setting had rules, and is still used. Today it would be refused: {s.problem}
        </p>
      )}
      {!s.canLock ? (
        <p className={styles.text}>One value for the whole region: no agency can set its own.</p>
      ) : s.agencies.length === 0 ? (
        <p className={styles.text}>{agencySummary(s)}</p>
      ) : (
        <details className={styles.agencies}>
          <summary>{agencySummary(s)}</summary>
          <dl>
            {agencyGroups(s).map((g) => (
              <div key={g.many}>
                <dt>{g.many.charAt(0).toUpperCase() + g.many.slice(1)}</dt>
                <Dd>{g.agencies.map((a) => a.name).join(', ')}</Dd>
              </div>
            ))}
          </dl>
        </details>
      )}
      <div className={styles.actions}>
        <Button id={changeButtonId(s.key)} onPress={onChange} isDisabled={isChecking || isWaiting}>
          <Pencil aria-hidden="true" />
          Change <span className="sr-only">{s.title}</span>
        </Button>
        {s.value !== null && (
          <Button onPress={onReset} isPending={isChecking} isDisabled={isWaiting}>
            <RotateCcw aria-hidden="true" />
            Reset to the default <span className="sr-only">for {s.title}</span>
          </Button>
        )}
      </div>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not check the reset" onDismiss={onDismissProblem} />
      )}
    </li>
  );
}
