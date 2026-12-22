// The list of connections' URL: whether retired ones are listed too. Anything but true is dropped.
import { z } from 'zod';

export const interfacesSearch = z.object({ retired: z.literal(true).optional().catch(undefined) });
