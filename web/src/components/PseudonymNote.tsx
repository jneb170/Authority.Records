import { Button } from './Button';
import { StatusMessage } from './StatusMessage';

/**
 * A victim pseudonym on an internal screen (roadmap 1.27). Where the agency's screens show pseudonyms, the server puts the
 * pseudonym in place of a victim's name for a user who may not see it (`withheld`), and beside it for one who may, whose
 * every view of the true name is recorded in the audit log. The screen only says which; the server decides.
 */
export function PseudonymNote({
  pseudonym,
  withheld,
  className,
}: {
  pseudonym: string | null | undefined;
  withheld: boolean | null | undefined;
  className?: string | undefined;
}) {
  if (!pseudonym) return null;
  return (
    <p className={className}>
      {withheld
        ? `Pseudonym on file: the victim is shown as ${pseudonym}. Their name, date of birth, address and phone are withheld from you.`
        : `Pseudonym on file: use ${pseudonym} on anything that leaves. Your view of the true name is recorded in the audit log.`}
    </p>
  );
}

/**
 * What the closed row of a vehicle or an item says of its driver or owner who has a pseudonym: who they are shown as, where
 * the name is withheld, or what to call them on anything that leaves. The opened row says the same beside the name.
 */
export function PersonInRowNote({
  as,
  pseudonym,
  withheld,
}: {
  /** "Driver" or "Owner". */
  as: string;
  pseudonym: string | null | undefined;
  withheld: boolean | null | undefined;
}) {
  if (!pseudonym && !withheld) return null;
  return (
    <p className="standIn">
      {withheld
        ? `${as}: ${pseudonym ?? 'Name withheld'} (pseudonym)`
        : `${as}: pseudonym on file, use ${pseudonym} on anything that leaves`}
    </p>
  );
}

/** What a form says about free text shown with a victim's details replaced, which only a user who may see them can change. */
export const textWithheldHint =
  'This text names a victim who has a pseudonym, so it is shown with their details replaced. Only a user who may see the victim’s name can change it.';

/** What a screen says of a vehicle shown without its record, plate and VIN, which only a user who may see the victim's name can see or change. */
export const vehicleWithheldHint =
  'This vehicle leads back to a victim who has a pseudonym, so its record, plate and VIN are withheld from you.';

/** Why the role of a vehicle listed as that victim's cannot be changed by a user it is withheld from. */
export const vehicleRoleHeldHint =
  'This is listed as the vehicle of a victim who has a pseudonym. Only a user who may see the victim’s name can change its role.';

/**
 * Text that names a victim who has a pseudonym, shown to a user who may see the true name (roadmap 1.27): the server sends
 * the text with the victim's name, phone, address and date of birth replaced by the pseudonym (`corrected`), which this
 * offers to put in the field, to be saved as any other change. Others cannot change the text until it is corrected.
 */
export function PseudonymCorrection({
  corrected,
  editing,
  changed,
  onApply,
}: {
  /** The text as corrected by the server (empty for a narrative whose title alone named the victim); nothing without it. */
  corrected: string | null | undefined;
  /** The record is being edited, so the correction can be put in the field. */
  editing: boolean;
  /** The field no longer holds the text the correction was made from: it would overwrite the change. */
  changed: boolean;
  onApply: () => void;
}) {
  if (corrected == null) return null;
  if (!editing)
    return (
      <StatusMessage kind="info">
        This text names a victim who has a pseudonym. Edit it to replace their details with the pseudonym; until then,
        only users who may see the victim’s name can change it.
      </StatusMessage>
    );
  return (
    <StatusMessage
      kind="info"
      actions={
        <Button onPress={onApply} isDisabled={changed}>
          Replace the victim’s details with the pseudonym
        </Button>
      }
    >
      {changed
        ? 'This text names a victim who has a pseudonym. Undo your change, or save it, to replace their details with the pseudonym.'
        : 'This text names a victim who has a pseudonym. Put the pseudonym in place of their name and withhold their phone, address and date of birth, then check the text and save.'}
    </StatusMessage>
  );
}
