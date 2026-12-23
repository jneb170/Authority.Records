// Where the user starts after signing in (roadmap 3.11 PR 11, D20): their own choice among the screens they can open, or what
// their agency gives them. Says so when the agency has locked it, or when a screen they chose no longer opens. Somebody who can
// open none of them starts where the menu does, and has nothing to choose here.
import { useState } from 'react';
import { Lock } from 'lucide-react';
import { mySetting, myStartingScreenKey, type MySettings } from '../../api/mySettings';
import { useSaveMySettings } from '../../api/useSaveMySettings';
import { useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { SelectField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { startingScreenOptions } from '../../layout/startingScreen';
import styles from './mySettings.module.css';

/** The option for no choice of their own; no value of the setting is spelt so. */
const none = '-';

export function StartingScreenSection({ mine }: { mine: MySettings }) {
  const user = useCurrentUser();
  const [notice, setNotice] = useState('');
  const save = useSaveMySettings({ onSaved: () => setNotice('Your starting screen is saved.') });
  const setting = mySetting(mine, myStartingScreenKey);
  const options = startingScreenOptions(user);
  if (!setting || options.length === 0) return null;

  const labelOf = (id: string | null | undefined) =>
    options.find((o) => o.id === id)?.label ?? (id === 'FirstList' ? 'First list you can read' : (id ?? 'Home'));
  const { ownValue, inheritedValue, lockedBy } = setting;
  // A screen that stopped opening for them is kept, and is not one of the options: the list shows what is used instead.
  const closed = ownValue !== null && !options.some((o) => o.id === ownValue);
  const saved = ownValue === null || closed ? none : ownValue;
  // The one on its way, until it is saved or refused.
  const shown = save.isPending ? (save.variables[0]?.value ?? none) : saved;
  const choose = (value: string | null) => {
    setNotice('');
    save.mutate([{ key: myStartingScreenKey, value }]);
  };

  return (
    <section aria-labelledby="my-start" className={styles.section}>
      <h2 id="my-start">Starting screen</h2>
      <p className={styles.note}>
        Where you start after signing in or changing agency. A link to a page still opens that page.
      </p>
      <div className={styles.row}>
        {lockedBy ? (
          <>
            <div className={styles.locked}>
              <span>You start on {labelOf(inheritedValue)}.</span>
              <span className={styles.lock}>
                <Lock aria-hidden="true" />
                {/* What a role gives is the agency's to give and to lock. */}
                Locked by your {lockedBy === 'Region' ? 'region' : 'agency'}
              </span>
              {ownValue !== null && (
                <span>Your own, {labelOf(ownValue)}, is kept and comes back when the lock is lifted.</span>
              )}
            </div>
            {ownValue !== null && mine.canSave && (
              <Button onPress={() => choose(null)} isPending={save.isPending}>
                Clear <span className="sr-only">your own starting screen</span>
              </Button>
            )}
          </>
        ) : (
          <SelectField
            label="Start on"
            options={[{ id: none, label: `What my agency gives me: ${labelOf(inheritedValue)}` }, ...options]}
            selectedKey={shown}
            isDisabled={!mine.canSave}
            onSelectionChange={(id) => {
              if (id !== shown) choose(id === none ? null : id);
            }}
            description={
              closed
                ? `You chose ${labelOf(ownValue)}, which you can’t open any more, so ${labelOf(inheritedValue)} is used.`
                : undefined
            }
          />
        )}
        <p role="status" className={styles.notice}>
          {notice}
        </p>
        {save.error && (
          <div className={styles.wide}>
            <ProblemMessage error={save.error} action="Could not save your starting screen" />
          </div>
        )}
      </div>
    </section>
  );
}
