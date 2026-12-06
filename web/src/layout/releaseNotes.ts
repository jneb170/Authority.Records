// Release notes (roadmap 2.9): one file kept in the repo, web/public/release-notes.json, newest release first. The
// newest release's version is "the version": the panel opens once per user after it changes, remembered in this browser.
import { queryOptions } from '@tanstack/react-query';

export interface Release {
  version: string;
  date: string;
  title: string;
  items: string[];
}

export interface ReleaseNotes {
  releases: Release[];
}

/** A static file next to the app, not an API route: it ships with the build, so it is exactly the running version's. */
export async function fetchReleaseNotes(signal?: AbortSignal): Promise<ReleaseNotes> {
  const response = await fetch(`${import.meta.env.BASE_URL}release-notes.json`, { signal, cache: 'no-cache' });
  if (!response.ok) throw new Error(`Release notes not available (${response.status}).`);
  const body = (await response.json()) as Partial<ReleaseNotes>;
  return { releases: Array.isArray(body.releases) ? body.releases : [] };
}

export const releaseNotesQuery = queryOptions({
  queryKey: ['release-notes'] as const,
  queryFn: ({ signal }) => fetchReleaseNotes(signal),
  staleTime: 10 * 60_000,
  retry: false,
});

const seenKey = (userId: string) => `authority.releaseNotes.seen.${userId}`;

export function lastSeenVersion(userId: string): string | null {
  try {
    return window.localStorage.getItem(seenKey(userId));
  } catch {
    return null;
  }
}

export function markSeen(userId: string, version: string): void {
  try {
    window.localStorage.setItem(seenKey(userId), version);
  } catch {
    // Storage blocked: the panel opens again next time.
  }
}
