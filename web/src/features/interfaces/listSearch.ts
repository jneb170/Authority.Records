// The interface screens' URLs. The list of connections: whether retired ones are listed too; anything but true is dropped.
import { z } from 'zod';

export const interfacesSearch = z.object({ retired: z.literal(true).optional().catch(undefined) });

/** The pages that match a connection's fields and codes: the mapping version, or the message type; anything else is dropped. */
export const matchSearch = z.object({
  type: z
    .string()
    .regex(/^[a-z0-9-]{1,64}\/\d{1,4}$/)
    .optional()
    .catch(undefined),
  mapping: z.guid().optional().catch(undefined),
});
