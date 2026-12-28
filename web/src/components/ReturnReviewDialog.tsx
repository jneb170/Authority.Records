// The dialog a reviewer returns a submitted report or supplement with (roadmap 1.1): it asks what its author must fix.
// Shared by the incident editor's review slot and the case page's supplement review, so both ask the same way, and by
// the reopen request (1.1 PR 8), which asks for a reason the same way with its own wording and limit.
import { useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../layout/actionSlot';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { Button } from './Button';
import { ProblemMessage } from './ProblemMessage';
import { TextField } from './fields';
import dialogStyles from './dialog.module.css';
import { useReportUnsaved } from './useUnsavedGuard';

/** The domain's limit on return comments (ReportReviewRules.MaxCommentsLength). */
export const reviewCommentsMax = 2000;

/** The validator's message for the field (`Comments`, or the request's own name for it), if that is what it refused. */
function fieldError(problem: ApiProblem, name: string): string | undefined {
  const errors = problem.problem.errors ?? {};
  const key = Object.keys(errors).find((k) => k.toLowerCase() === name.toLowerCase());
  return key ? errors[key]?.[0] : undefined;
}

const commentsRequired = 'Say what the author must fix.';

export interface ReturnReviewDialogProps {
  busy: boolean;
  /** The dialog's heading and the form's name: "Return this report?". */
  title: string;
  /** What happens next, under the heading. */
  lead: string;
  /** The comments field's id. */
  fieldId: string;
  /** How a failure is introduced: "Could not return the report". */
  failureAction: string;
  onCancel: () => void;
  /**
   * Sends the return. Resolves once it is done or refused in a way that ends the step (the caller then says why), and
   * throws only what the dialog keeps for another try: a validation error, or a failure to get an answer.
   */
  onConfirm: (comments: string) => Promise<void>;
  /** The field's label. Default: "What must be fixed". */
  fieldLabel?: string;
  /** The request property the server names the field by in a validation error. Default: `comments`. */
  fieldName?: string;
  /** What an empty field is told. Default: "Say what the author must fix." */
  requiredMessage?: string;
  /** The longest text the server takes. Default: the return comments' limit. */
  maxLength?: number;
  /** What the field starts with: words typed before, when a refusal closed the dialog. Default: empty. */
  initialText?: string;
  /** The confirm button, and its label while sending. Default: "Return", "Returning…". */
  confirmLabel?: string;
  busyLabel?: string;
}

/**
 * Asks what the author must fix, as TakeOverDialog asks its reason: the field has the focus, Enter in the field does
 * not send (it is several lines), a missing or refused comment is said on the field and focuses it, and a failure to
 * get an answer keeps the dialog and the text so it can be sent again.
 */
export function ReturnReviewDialog({
  busy,
  title,
  lead,
  fieldId,
  failureAction,
  onCancel,
  onConfirm,
  fieldLabel = 'What must be fixed',
  fieldName = 'comments',
  requiredMessage = commentsRequired,
  maxLength = reviewCommentsMax,
  initialText = '',
  confirmLabel = 'Return',
  busyLabel = 'Returning…',
}: ReturnReviewDialogProps) {
  const [comments, setComments] = useState(initialText);
  // Open only while shown: what is typed counts as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(true);
  const [error, setError] = useState<string>();
  const [failure, setFailure] = useState<unknown>();
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const trimmed = comments.trim();
    const invalid = !trimmed
      ? requiredMessage
      : trimmed.length > maxLength
        ? `Must be ${maxLength} characters or fewer.`
        : undefined;
    if (invalid) {
      setError(invalid);
      field.current?.focus();
      return;
    }
    setError(undefined);
    setFailure(undefined);
    try {
      await onConfirm(trimmed);
    } catch (e) {
      const onComments =
        e instanceof ApiProblem && e.code === ProblemCodes.validation ? fieldError(e, fieldName) : undefined;
      if (onComments) {
        setError(onComments);
        field.current?.focus();
      } else {
        // Any other refusal the dialog cannot fix on the field is shown in it as the server words it.
        setFailure(e); // offline, rate limited, the server failing: keep the comments, so they can be sent again
      }
    }
  };

  return (
    <ModalOverlay
      isOpen
      onOpenChange={(open) => !open && !busy && onCancel()}
      isDismissable={!busy}
      isKeyboardDismissDisabled={busy}
      className={dialogStyles.overlay}
    >
      <Modal className={dialogStyles.modal}>
        <Dialog role="alertdialog" className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            {title}
          </Heading>
          <form onSubmit={(e) => void submit(e)} noValidate aria-label={title.replace(/\?$/, '')}>
            <p className={dialogStyles.body}>{lead}</p>
            <TextField
              id={fieldId}
              label={fieldLabel}
              isRequired
              multiline
              rows={4}
              // The dialog opens to ask for the comments: focus starts there (WAI-ARIA APG dialog pattern).
              // eslint-disable-next-line jsx-a11y/no-autofocus
              autoFocus
              inputRef={field}
              value={comments}
              onChange={(v) => {
                setComments(v);
                if (error) setError(undefined);
              }}
              error={error}
              maxLength={maxLength}
              description={`Up to ${maxLength} characters.`}
            />
            {failure !== undefined && <ProblemMessage error={failure} action={failureAction} />}
            <div className={dialogStyles.actions}>
              <Button onPress={onCancel} isDisabled={busy}>
                Cancel
              </Button>
              <Button type="submit" variant="primary" isDisabled={busy}>
                {busy ? busyLabel : confirmLabel}
              </Button>
            </div>
          </form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}
