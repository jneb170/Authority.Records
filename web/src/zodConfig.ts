// Imported first by main.tsx, before any module defines a schema. Zod compiles object schemas with new Function()
// unless told not to, and probes for eval when a schema is built; the CSP allows no eval (SecurityHeadersMiddleware),
// so the probe alone would report a violation.
import { z } from 'zod';

z.config({ jitless: true });
