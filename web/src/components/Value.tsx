// What somebody entered or chose, against the app's own words (tokens.css, --value-weight). A field's control and a
// fact list's <dd> give their text the value look by themselves (fields.module.css, theme/global.css); what the app says
// where a value would stand ("Not recorded", "—", "[Withheld]") must not take it, or it reads as an entry. This file is
// the one place that knows those words and marks them.
import type { ComponentProps, ReactNode } from 'react';

/**
 * Words only the app writes where a value would stand: nothing was entered, or the reader may not see it. No picklist
 * item and no typed entry reads like one of these, so a value that is exactly one of them is the app's. A word an
 * officer may also choose or type ("None", "Unknown") is not here: the screen that falls back to it marks it with
 * `StandIn` (or `Dd`'s `standIn`), because only the screen knows which it is.
 */
const appWords = new Set([
  '—',
  '…',
  'Not recorded',
  'Not set',
  'Not answered',
  'Not answered yet',
  'Not given',
  'Not named',
  'Not available',
  'Not shown to you',
  'Not known yet',
  'Not said yet',
  'None recorded',
  'None chosen',
  'None given',
  'None seen',
  'Name withheld',
  'Withheld',
  '[Withheld]',
  'No reason given',
  'Loading…',
  'Could not load this value',
  'Unknown value',
  'The plate the report names',
]);

/** Whether a shown value, with or without a full stop, is the app's own stand-in for one ("Not recorded"), not something entered. */
export const isStandIn = (value: unknown): boolean =>
  typeof value === 'string' && appWords.has(value.trim().replace(/\.$/, ''));

/** The app's words where a value would stand: quiet, never in the value look. */
export function StandIn({ children, className }: { children: ReactNode; className?: string | undefined }) {
  return <span className={['standIn', className].filter(Boolean).join(' ')}>{children}</span>;
}

export interface DdProps extends ComponentProps<'dd'> {
  /**
   * The text is the app's, not an entry: a fallback an officer could also have typed ("None"), or a sentence of the
   * app's own. Text that is exactly one of the app's stand-in words is marked without it.
   */
  standIn?: boolean | undefined;
}

/**
 * A fact's value: a <dd>, which takes the value look from the global styles, marked as the app's words when it holds
 * one of its stand-ins. Every fact list uses it instead of a bare <dd> (theme/valueLook.test.tsx).
 */
export function Dd({ standIn, children, ...rest }: DdProps) {
  return (
    <dd {...rest} data-stand-in={standIn || isStandIn(children) ? true : undefined}>
      {children}
    </dd>
  );
}
