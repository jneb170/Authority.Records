// The words the roles screens share for permissions, lists and names (roadmap 1.3R PR 6).
import type { PermissionEntry } from './api';

/** A permission in the catalogue's words, or its code where the catalogue does not have it. */
export const describe = (catalog: readonly PermissionEntry[], permission: string) =>
  catalog.find((e) => e.permission === permission)?.description ?? permission;

/** "1 change", "3 changes". */
export const count = (n: number, one: string, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;
