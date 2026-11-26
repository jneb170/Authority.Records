import { Button as AriaButton, type ButtonProps as AriaButtonProps } from 'react-aria-components';
import styles from './Button.module.css';

export type ButtonVariant = 'primary' | 'secondary' | 'quiet' | 'danger';

export interface ButtonProps extends AriaButtonProps {
  variant?: ButtonVariant;
}

/** A button. Primary for the one main action on a screen, secondary for the rest, quiet inside toolbars. */
export function Button({ variant = 'secondary', className, ...props }: ButtonProps) {
  return (
    <AriaButton
      {...props}
      className={[styles.button, styles[variant], typeof className === 'string' ? className : '']
        .filter(Boolean)
        .join(' ')}
    />
  );
}
