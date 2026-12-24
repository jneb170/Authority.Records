// The (i) beside a field's label that shows its help (backlog-react-usability item A): an explanation that a user needs
// once, not on every visit, so it no longer stands under the field. A press, a tap or Enter or Space on the button opens
// it in a popover; Escape, a press outside or the button again closes it, and focus goes back to the button. The text
// is also the field's description for a screen reader (`FieldHelpText`), so it is read with the field as before: the
// popover only shows it. Errors, warnings, cautions, a time zone and what a field holds now stay visible as the field's
// `description`; only help moves here.
import { useId, type ReactNode } from 'react';
import { Button as AriaButton, Dialog, DialogTrigger, Popover } from 'react-aria-components';
import { Info } from 'lucide-react';
import styles from './InfoTip.module.css';

export interface InfoTipProps {
  /** The field's label: the button's description ("Help", then the label) and the popover's name. */
  label: string;
  children: ReactNode;
}

export function InfoTip({ label, children }: InfoTipProps) {
  const fieldId = useId();
  return (
    <DialogTrigger>
      {/* Named "Help" alone, with the field's label as its description: a name that held the label would also answer a
          search for the field's own control by its label. slot={null}: inside a Select or ComboBox the button must not
          take the field's own trigger context. data-info-tip: code that focuses a field's first button skips this one. */}
      <AriaButton
        slot={null}
        data-info-tip
        aria-label="Help"
        aria-describedby={fieldId}
        className={styles.trigger}
        // An arrow pressed here is not for the control around the label: in a group of radio buttons it would choose an answer.
        onKeyDown={(e) => {
          if (!e.key.startsWith('Arrow')) e.continuePropagation();
        }}
      >
        <Info aria-hidden="true" />
      </AriaButton>
      <span id={fieldId} hidden>
        {label}
      </span>
      <Popover placement="bottom start" offset={4} className={styles.popover}>
        <Dialog aria-label={`Help: ${label}`} className={styles.dialog}>
          {children}
        </Dialog>
      </Popover>
    </DialogTrigger>
  );
}

/**
 * The help as a screen reader reads it with the field: visually hidden, after the field's visible description, with a
 * space before it so the two do not run together.
 */
export function FieldHelpText({ help }: { help: ReactNode }) {
  return (
    <>
      {' '}
      <span className="sr-only">{help}</span>
    </>
  );
}
