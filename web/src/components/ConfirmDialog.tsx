import { useId, type ReactNode } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../layout/actionSlot';
import { Button } from './Button';
import styles from './dialog.module.css';

export interface ConfirmDialogProps {
  isOpen: boolean;
  title: string;
  confirmLabel: string;
  cancelLabel?: string;
  /** `primary` for a step that is weighty but not destructive (turning a connection on); `danger` unless given. */
  confirmVariant?: 'primary' | 'danger';
  /**
   * Has a screen reader say the body when the dialog opens, after its title: focus lands on Cancel, past it. For a question
   * whose body is what the person agrees to; not for a body with fields, whose labels it would read out in a row.
   */
  announceBody?: boolean;
  onConfirm: () => void;
  onCancel: () => void;
  children?: ReactNode;
}

/**
 * A modal question. React Aria traps focus, labels the dialog by its heading, closes on Escape (as cancel) and
 * returns focus to where it was. Cancel is first and takes focus, so Enter never confirms a destructive choice by
 * accident.
 */
export function ConfirmDialog({
  isOpen,
  title,
  confirmLabel,
  cancelLabel = 'Cancel',
  confirmVariant = 'danger',
  announceBody = false,
  onConfirm,
  onCancel,
  children,
}: ConfirmDialogProps) {
  const bodyId = useId();
  return (
    <ModalOverlay isOpen={isOpen} onOpenChange={(open) => !open && onCancel()} isDismissable className={styles.overlay}>
      <Modal className={styles.modal}>
        <Dialog role="alertdialog" className={styles.dialog} aria-describedby={announceBody ? bodyId : undefined}>
          <Heading slot="title" className={styles.title}>
            {title}
          </Heading>
          {children && (
            <div id={bodyId} className={styles.body}>
              {children}
            </div>
          )}
          <div className={styles.actions}>
            {/* Initial focus inside a modal dialog is the dialog pattern (WAI-ARIA APG), not a page-load jump. */}
            {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
            <Button autoFocus onPress={onCancel}>
              {cancelLabel}
            </Button>
            <Button variant={confirmVariant} onPress={onConfirm}>
              {confirmLabel}
            </Button>
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}
