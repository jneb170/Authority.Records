// Who may open the names routes (routes.tsx). A user who cannot read names gets "Page not found" (requireRead,
// layout/areas.ts), except on the new-name form for a role that may create names without reading them.
import { Permissions } from '../../auth/permissions';
import { hasPermission } from '../../auth/session';
import { requireRead } from '../../layout/areas';

type Context = { context: { user: Parameters<typeof requireRead>[0] } };

export const readable = ({ context }: Context) => requireRead(context.user, Permissions.nameRead);
// Deliberately wider than `readable`: the new-name form serves a role that may create names without reading them
// (it says "Name No. N created." and stays, NameCreateScreen.tsx). Do not narrow it to `name.read`.
export const creatable = ({ context }: Context) =>
  requireRead(
    context.user,
    hasPermission(context.user, Permissions.nameRead) ? Permissions.nameRead : Permissions.nameWrite,
  );
