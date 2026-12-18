// A name's photos over /api/v1/names/{id}/mugshots (Modules.Records.UI/Api/MugshotApiEndpoints.cs, 1.25 PR 12b): add
// one, make one the primary photo, remove one (classic retirement B8c). The server decides who may (records.write and
// name.write), and when: not while someone else holds the name's lock, never on a name merged away. The type and size
// checked here are a hint only; the server reads the kind from the bytes.
import { api, postFormWithProgress, unwrap, type UploadProgress } from '../../../api/client';
import type { components } from '../../../api/schema.gen';

export type MugshotUploadResponse = components['schemas']['MugshotUploadResponse'];

/** The gallery's key: the photos read with GET /names/{id}/mugshots (nameMugshotsQuery). */
export const namePhotosKey = (nameId: string) => ['names', 'mugshots', nameId] as const;

/** What the server takes (MugshotImages): JPEG, PNG and WebP. */
export const photoTypes = ['image/jpeg', 'image/png', 'image/webp'] as const;

/** At most 5 MB a photo (MugshotImages.MaxBytes). */
export const maxPhotoBytes = 5 * 1024 * 1024;

/** What is wrong with a chosen file before it is sent, or undefined: the server still checks its bytes. */
export function checkPhoto(file: File): string | undefined {
  if (file.size === 0) return 'This file is empty. Choose a photo.';
  if (file.size > maxPhotoBytes) return 'This file is larger than 5 MB. Choose a smaller photo.';
  // A browser that cannot tell the type reports none: the server decides from the bytes.
  if (file.type && !(photoTypes as readonly string[]).includes(file.type)) return 'Choose a JPEG, PNG or WebP photo.';
  return undefined;
}

/** "1.2 MB", "340 KB": the size as the Blazor gallery showed it. */
export function formatPhotoSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${trim(bytes / 1024)} KB`;
  return `${trim(bytes / 1024 / 1024)} MB`;
}

const trim = (n: number) => (Math.round(n * 10) / 10).toString();

/**
 * Adds a photo to the name (POST /names/{id}/mugshots, multipart): the file and whether it becomes the primary photo
 * (the first photo always does). The capture time is left to the server (now), as the Blazor gallery left it. Answers
 * the new photo's id and the gallery read back.
 */
export function uploadNamePhoto(
  nameId: string,
  file: File,
  makePrimary: boolean,
  options: { onProgress?: UploadProgress; signal?: AbortSignal } = {},
): Promise<MugshotUploadResponse> {
  const form = new FormData();
  form.append('makePrimary', makePrimary ? 'true' : 'false');
  form.append('file', file, file.name);
  return postFormWithProgress<MugshotUploadResponse>(
    `/api/v1/names/${encodeURIComponent(nameId)}/mugshots`,
    form,
    options,
  );
}

/** Makes the photo the name's primary one (the list's thumbnail and the profile's large photo). */
export const makePrimaryNamePhoto = (nameId: string, mugshotId: string) =>
  unwrap(() =>
    api.POST('/api/v1/names/{id}/mugshots/{mugshotId}/primary', { params: { path: { id: nameId, mugshotId } } }),
  );

/** Takes the photo off the name; another becomes the primary one if this was. */
export const removeNamePhoto = (nameId: string, mugshotId: string) =>
  unwrap(() => api.DELETE('/api/v1/names/{id}/mugshots/{mugshotId}', { params: { path: { id: nameId, mugshotId } } }));
