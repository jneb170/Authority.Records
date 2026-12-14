import type { ReactNode } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../layout/actionSlot';
import { Button } from './Button';
import styles from './ConfirmDialog.module.css';

export interface ConfirmDialogProps {
  isOpen: boolean;
  title: string;
  confirmLabel: string;
  cancelLabel?: string;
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
  onConfirm,
  onCancel,
  children,
}: ConfirmDialogProps) {
  return (
    <ModalOverlay isOpen={isOpen} onOpenChange={(open) => !open && onCancel()} isDismissable className={styles.overlay}>
      <Modal className={styles.modal}>
        <Dialog role="alertdialog" className={styles.dialog}>
          <Heading slot="title" className={styles.title}>
            {title}
          </Heading>
          {children && <div className={styles.body}>{children}</div>}
          <div className={styles.actions}>
            {/* Initial focus inside a modal dialog is the dialog pattern (WAI-ARIA APG), not a page-load jump. */}
            {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
            <Button autoFocus onPress={onCancel}>
              {cancelLabel}
            </Button>
            <Button variant="danger" onPress={onConfirm}>
              {confirmLabel}
            </Button>
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}
