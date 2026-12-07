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

/** What a form says about free text shown with a victim's details replaced, which only a user who may see them can change. */
export const textWithheldHint =
  'This text names a victim who has a pseudonym, so it is shown with their details replaced. Only a user who may see the victim’s name can change it.';
