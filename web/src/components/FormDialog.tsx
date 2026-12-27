import type { ReactNode } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../layout/actionSlot';
import styles from './dialog.module.css';
import { useReportUnsaved } from './useUnsavedGuard';

export interface FormDialogProps {
  isOpen: boolean;
  title: string;
  /** Escape, or a press outside the dialog, cancels. */
  onCancel: () => void;
  /** The form: its fields, its own error and its actions. */
  children: ReactNode;
  /** The id of what a screen reader reads with the title as the dialog opens: the focus lands past it, on the first field. */
  describedBy?: string | undefined;
  /** False for a choice that is nothing to lose: this tab does not count as editing while the dialog is open. */
  holdsInput?: boolean;
}

/**
 * A modal dialog that asks for something (a name, a choice), as ConfirmDialog asks a question: React Aria traps focus,
 * labels it by its heading, closes on Escape (as cancel) and returns focus to where it was. The form inside puts the
 * focus on its first field (the dialog pattern) and owns its buttons. The box fits the viewport and scrolls, and the
 * form's last child, its button row, stays in view (`dialog.module.css`, roadmap 1.23 D13).
 */
export function FormDialog({ isOpen, title, onCancel, children, describedBy, holdsInput = true }: FormDialogProps) {
  // A form dialog counts as unsaved input while it is open (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(isOpen && holdsInput);
  return (
    <ModalOverlay isOpen={isOpen} onOpenChange={(open) => !open && onCancel()} isDismissable className={styles.overlay}>
      <Modal className={`${styles.modal} ${styles.wide}`}>
        <Dialog className={styles.dialog} aria-describedby={describedBy}>
          <Heading slot="title" className={styles.title}>
            {title}
          </Heading>
          {children}
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}
