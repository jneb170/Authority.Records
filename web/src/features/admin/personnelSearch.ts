// The personnel list's search parameters (roadmap 1.3R, PR 7), apart from the routes so that the screen can use their type. Inactive
// accounts, and only those nobody has said to be agency personnel or not, are listed only when asked; anything but true is dropped.
import { z } from 'zod';

const asked = z.boolean().optional().catch(undefined);

export const personnelSearch = z.object({ inactive: asked, unsaid: asked });

export type PersonnelSearch = z.infer<typeof personnelSearch>;
