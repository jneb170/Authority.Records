// The user's default theme and density (roadmap 3.11, D26): what a device shows where they have chosen nothing. Set here, a
// default leaves this device as it is where something was chosen on it, says so, and offers the way back to the default.
import { useRef, useState } from 'react';
import { myDensityKey, mySettingValue, myThemeKey, type MySettings } from '../../api/mySettings';
import { useSaveMySettings } from '../../api/useSaveMySettings';
import { Button } from '../../components/Button';
import { SelectField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { densityOptions, themeOptions } from '../../theme/choices';
import { clearDensity, clearTheme, useDeviceChoices } from '../../theme/preferences';
import styles from './mySettings.module.css';

export function DisplaySection({ mine }: { mine: MySettings }) {
  const device = useDeviceChoices();
  return (
    <section aria-labelledby="my-display" className={styles.section}>
      <h2 id="my-display">Theme and density</h2>
      <p className={styles.note}>
        Your default is used on any device where you have not chosen. A choice made on a device, under Display in the
        menu, always comes first there.
      </p>
      <Choice
        mine={mine}
        settingKey={myThemeKey}
        name="theme"
        options={themeOptions}
        onDevice={device.theme}
        clearDevice={clearTheme}
      />
      <Choice
        mine={mine}
        settingKey={myDensityKey}
        name="density"
        options={densityOptions}
        onDevice={device.density}
        clearDevice={clearDensity}
      />
    </section>
  );
}

function Choice({
  mine,
  settingKey,
  name,
  options,
  onDevice,
  clearDevice,
}: {
  mine: MySettings;
  settingKey: string;
  name: 'theme' | 'density';
  options: { id: string; label: string }[];
  /** What was chosen on this device, or null. */
  onDevice: string | null;
  clearDevice: () => void;
}) {
  const row = useRef<HTMLDivElement>(null);
  const [notice, setNotice] = useState('');
  const save = useSaveMySettings({ onSaved: () => setNotice(`Your default ${name} is saved.`) });
  const labelOf = (id: string | null | undefined) => options.find((o) => o.id === id)?.label ?? 'not known';
  const saved = mySettingValue(mine, settingKey);
  // The one on its way, until it is saved or refused.
  const shown = (save.isPending ? save.variables[0]?.value : undefined) ?? saved;

  return (
    <div
      ref={row}
      className={`${styles.row} ${styles.choice}`}
      role="group"
      aria-label={name === 'theme' ? 'Theme' : 'Density'}
      tabIndex={-1}
    >
      <SelectField
        label={`Default ${name}`}
        options={options}
        selectedKey={shown ?? undefined}
        isDisabled={!mine.canSave}
        onSelectionChange={(value) => {
          if (value === shown) return;
          setNotice('');
          save.mutate([{ key: settingKey, value }]);
        }}
      />
      <div className={styles.device}>
        <p>
          {onDevice === null ? (
            <>This device uses your default.</>
          ) : (
            <>
              You chose {labelOf(onDevice)} on this device, so it is used here
              {onDevice === saved ? '.' : ` and not your default, ${labelOf(saved)}.`}
            </>
          )}
        </p>
        {onDevice !== null && (
          <Button
            onPress={() => {
              clearDevice();
              setNotice(`This device uses your default ${name} now: ${labelOf(saved)}.`);
              // The button is gone with the choice, and the keyboard would start at the top of the page again.
              row.current?.focus();
            }}
          >
            Use my default on this device <span className="sr-only">({name})</span>
          </Button>
        )}
      </div>
      <p role="status" className={styles.notice}>
        {notice}
      </p>
      {save.error && (
        <div className={styles.wide}>
          <ProblemMessage error={save.error} action={`Could not save your default ${name}`} />
        </div>
      )}
    </div>
  );
}
