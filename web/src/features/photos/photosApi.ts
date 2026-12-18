// A name's or an arrest's photos over /api/v1/{names,arrests}/{id}/mugshots (Modules.Records.UI/Api/
// MugshotApiEndpoints.cs, 1.25 PR 12b): read them, add one, make one the primary photo, remove one (classic retirement
// B8c for a name, B11 for an arrest). The server decides who may (records.read to see them; records.write and the
// record's write permission to change them), and when: a name's not while someone else holds its lock and never once
// merged away; an arrest's freely as a draft, under the editor's lock afterwards, never once closed. The type and size
// checked here are a hint only; the server reads the kind from the bytes.
import { queryOptions } from '@tanstack/react-query';
import { api, postFormWithProgress, unwrap, type UploadProgress } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type MugshotUploadResponse = components['schemas']['MugshotUploadResponse'];
export type Mugshot = components['schemas']['MugshotDto'];

/** The record whose photos these are. */
export interface PhotoOwner {
  kind: 'name' | 'arrest';
  id: string;
}

const area = (owner: PhotoOwner) => (owner.kind === 'name' ? 'names' : 'arrests');

/** The record's photos in the cache: a name's under the key the name screen always used. */
export const photosKey = (owner: PhotoOwner) =>
  owner.kind === 'name' ? (['names', 'mugshots', owner.id] as const) : (['arrests', 'mugshots', owner.id] as const);

/** The record's photos, the primary first (GET /api/v1/{names,arrests}/{id}/mugshots, records.read). */
export const photosQuery = (owner: PhotoOwner) =>
  queryOptions({
    queryKey: photosKey(owner),
    queryFn: ({ signal }) => {
      const params = { path: { id: owner.id } };
      return owner.kind === 'name'
        ? unwrap(() => api.GET('/api/v1/names/{id}/mugshots', { signal, params }))
        : unwrap(() => api.GET('/api/v1/arrests/{id}/mugshots', { signal, params }));
    },
    staleTime: 60_000,
  });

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
 * Adds a photo to the record (POST /{names,arrests}/{id}/mugshots, multipart): the file and whether it becomes the
 * primary photo (the first photo always does). The capture time is left to the server (now), as the Blazor gallery left
 * it. Answers the new photo's id and the gallery read back.
 */
export function uploadPhoto(
  owner: PhotoOwner,
  file: File,
  makePrimary: boolean,
  options: { onProgress?: UploadProgress; signal?: AbortSignal } = {},
): Promise<MugshotUploadResponse> {
  const form = new FormData();
  form.append('makePrimary', makePrimary ? 'true' : 'false');
  form.append('file', file, file.name);
  return postFormWithProgress<MugshotUploadResponse>(
    `/api/v1/${area(owner)}/${encodeURIComponent(owner.id)}/mugshots`,
    form,
    options,
  );
}

/** Makes the photo the record's primary one (the list's thumbnail and the record's large photo). */
export const makePrimaryPhoto = (owner: PhotoOwner, mugshotId: string) => {
  const params = { path: { id: owner.id, mugshotId } };
  return owner.kind === 'name'
    ? unwrap(() => api.POST('/api/v1/names/{id}/mugshots/{mugshotId}/primary', { params }))
    : unwrap(() => api.POST('/api/v1/arrests/{id}/mugshots/{mugshotId}/primary', { params }));
};

/** Takes the photo off the record; another becomes the primary one if this was. */
export const removePhoto = (owner: PhotoOwner, mugshotId: string) => {
  const params = { path: { id: owner.id, mugshotId } };
  return owner.kind === 'name'
    ? unwrap(() => api.DELETE('/api/v1/names/{id}/mugshots/{mugshotId}', { params }))
    : unwrap(() => api.DELETE('/api/v1/arrests/{id}/mugshots/{mugshotId}', { params }));
};
