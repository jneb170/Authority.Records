// Files on a record (roadmap 1.8): the owner's list and upload (/{owners}/{id}/attachments, for the four reports and,
// since PR 4c, the four index records) and every other step by the attachment's id (/attachments/{id}). The server
// decides who sees, adds, labels, removes, restores and clears a file, and which are withheld (D10, D12, D13); the shared
// section (components/AttachmentsSection.tsx) only offers what the owner says it may and shows the server's refusal.
import { queryOptions } from '@tanstack/react-query';
import { api, postFormWithProgress, unwrap, type UploadProgress } from './client';
import { fetchFile, type DownloadedFile } from './download';
import type { components } from './schema.gen';

export type Attachment = components['schemas']['AttachmentDto'];
export type AttachmentList = components['schemas']['AttachmentListDto'];
export type UpdateAttachmentRequest = components['schemas']['UpdateAttachmentRequest'];

/** The record types that take files, as their routes name them: the four reports, then the four index records (PR 4c). */
export type AttachmentOwnerRoute =
  'incidents' | 'arrests' | 'citations' | 'cases' | 'names' | 'locations' | 'property' | 'vehicles';

export const attachmentKeys = {
  all: ['attachments'] as const,
  /** Every list of one record's files, with or without the removed ones. */
  owner: (route: AttachmentOwnerRoute, id: string) => ['attachments', route, id] as const,
  list: (route: AttachmentOwnerRoute, id: string, includeRemoved: boolean) =>
    ['attachments', route, id, { includeRemoved }] as const,
};

/** What an upload sends with the file (AttachmentUploadForm): the text parts, empty ones left out. */
export interface AttachmentUploadFields {
  file: File;
  typeCode: string;
  title: string;
  description: string;
  /** The instant with its offset ("2026-11-20T14:30:00-06:00"); the server refuses one without (PR 5). Empty for none. */
  takenAt: string;
}

function listRoute(route: AttachmentOwnerRoute, id: string, includeRemoved: boolean, signal: AbortSignal | undefined) {
  const params = { path: { id }, query: { includeRemoved } };
  switch (route) {
    case 'incidents':
      return api.GET('/api/v1/incidents/{id}/attachments', { params, signal });
    case 'arrests':
      return api.GET('/api/v1/arrests/{id}/attachments', { params, signal });
    case 'citations':
      return api.GET('/api/v1/citations/{id}/attachments', { params, signal });
    case 'cases':
      return api.GET('/api/v1/cases/{id}/attachments', { params, signal });
    case 'names':
      return api.GET('/api/v1/names/{id}/attachments', { params, signal });
    case 'locations':
      return api.GET('/api/v1/locations/{id}/attachments', { params, signal });
    case 'property':
      return api.GET('/api/v1/property/{id}/attachments', { params, signal });
    case 'vehicles':
      return api.GET('/api/v1/vehicles/{id}/attachments', { params, signal });
  }
}

/**
 * One record's files in sequence order, the removed ones too when asked by a holder of records.delete (the server ignores
 * it for anyone else), and whether a file this user adds now would be withheld from them (`newFilesWithheld`, D12).
 */
export const attachmentsQuery = (route: AttachmentOwnerRoute, id: string, includeRemoved: boolean) =>
  queryOptions({
    queryKey: attachmentKeys.list(route, id, includeRemoved),
    queryFn: ({ signal }) => unwrap(() => listRoute(route, id, includeRemoved, signal)),
  });

/**
 * Uploads a file to the record (POST /{owners}/{id}/attachments, multipart), reporting how much has gone. The text parts
 * go before the file, so the server has them however the body ends; an empty one is left out (none).
 */
export function uploadAttachment(
  route: AttachmentOwnerRoute,
  id: string,
  fields: AttachmentUploadFields,
  options: { onProgress?: UploadProgress; signal?: AbortSignal } = {},
): Promise<Attachment> {
  const form = new FormData();
  if (fields.typeCode) form.append('typeCode', fields.typeCode);
  form.append('title', fields.title);
  if (fields.description) form.append('description', fields.description);
  if (fields.takenAt) form.append('takenAt', fields.takenAt);
  form.append('file', fields.file, fields.file.name);
  return postFormWithProgress<Attachment>(`/api/v1/${route}/${encodeURIComponent(id)}/attachments`, form, options);
}

/** Saves the file's label (D7): every detail is sent, a description or time left empty is cleared. */
export const updateAttachment = (id: string, body: UpdateAttachmentRequest) =>
  unwrap(() => api.PATCH('/api/v1/attachments/{id}', { params: { path: { id } }, body }));

/** Removes the file, with the reason (D8): a soft delete a holder of records.delete can undo. */
export const removeAttachment = (id: string, reason: string) =>
  unwrap(() => api.DELETE('/api/v1/attachments/{id}', { params: { path: { id } }, body: { reason } }));

export const restoreAttachment = (id: string) =>
  unwrap(() => api.POST('/api/v1/attachments/{id}/restore', { params: { path: { id } } }));

/**
 * Confirms that a report's file neither names nor shows a protected victim (D13), so users without records.pseudonym see
 * it. `pseudonymsRecordedUpToUtc` and `version` are the file's values as the holder saw them: a pseudonym recorded since
 * refuses the clearing (`attachment.clear.changed`), and so does a change to the file (`concurrency`).
 */
export const clearAttachment = (id: string, pseudonymsRecordedUpToUtc: string, version: number) =>
  unwrap(() =>
    api.POST('/api/v1/attachments/{id}/clear-protected-names', {
      params: { path: { id } },
      body: {
        pseudonymsRecordedUpToUtc: `${pseudonymsRecordedUpToUtc.replace(/Z$/, '')}Z`,
        expectedVersion: version,
      },
    }),
  );

/** Withdraws a file's clearance, with the reason (D13): it is withheld again wherever a pseudonym is in force. */
export const unclearAttachment = (id: string, reason: string) =>
  unwrap(() =>
    api.POST('/api/v1/attachments/{id}/unclear-protected-names', { params: { path: { id } }, body: { reason } }),
  );

/**
 * An image's bytes for the preview (GET /attachments/{id}/content, D17): read through the client, so the page's agency
 * is stated and a refusal is the server's problem, and shown from a blob URL the preview revokes when it closes.
 */
export const readAttachmentContent = (id: string, signal?: AbortSignal) =>
  unwrap(() => api.GET('/api/v1/attachments/{id}/content', { params: { path: { id } }, parseAs: 'blob', signal }));

/** The file as a download (POST /attachments/{id}/download), a numbered output named by the server (D17, D23). */
export const downloadAttachment = (id: string, fallbackName: string): Promise<DownloadedFile> =>
  fetchFile(
    () => api.POST('/api/v1/attachments/{id}/download', { params: { path: { id } }, parseAs: 'blob' }),
    fallbackName,
  );

/**
 * The content types each kind takes (RecordFileKinds.ByContentType), for the file picker and the browser's hint only: the
 * server reads the kind from the bytes. HEIC and HEIF are left out of the picker (A12), so an iPhone hands over a JPEG;
 * a HEIC file chosen another way is still sent, and the server decides.
 */
export const attachmentKindTypes: Record<string, { label: string; types: readonly string[] }> = {
  Image: { label: 'images', types: ['image/jpeg', 'image/png', 'image/webp', 'image/gif', 'image/tiff'] },
  Pdf: { label: 'PDFs', types: ['application/pdf'] },
  OfficeDocument: {
    label: 'Word and Excel documents',
    types: [
      'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
      'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    ],
  },
  Text: { label: 'plain text files', types: ['text/plain', 'text/csv'] },
  // Browsers and phones differ in what they call each.
  Audio: {
    label: 'sound recordings',
    types: ['audio/mpeg', 'audio/mp3', 'audio/wav', 'audio/x-wav', 'audio/vnd.wave', 'audio/mp4', 'audio/x-m4a'],
  },
};

/**
 * Content types the browser may also report for a kind's files, never offered in the picker: the server takes them, or
 * says what to do about them (an older Office file, or one with macros). Windows with Excel on it reports a CSV file, which
 * is text, as a workbook. Every `text/` type may be a text file (`kindsOfType`).
 */
const otherKindTypes: Record<string, readonly string[]> = {
  Image: ['image/heic', 'image/heif'],
  OfficeDocument: [
    'application/msword',
    'application/vnd.ms-excel',
    'application/vnd.ms-word.document.macroenabled.12',
    'application/vnd.ms-excel.sheet.macroenabled.12',
  ],
  Text: ['application/json', 'application/vnd.ms-excel'],
  Audio: ['audio/mp4a-latm'],
};

/** The types the picker offers for the agency's kinds (`attachmentFileKinds`), in the kinds' order. */
export function pickerTypes(kinds: readonly string[]): string[] {
  return kinds.flatMap((k) => attachmentKindTypes[k]?.types ?? []);
}

/** The kinds a content type the browser reported may be, or none. */
export function kindsOfType(type: string): string[] {
  const t = type.toLowerCase();
  return Object.entries(attachmentKindTypes)
    .filter(
      ([kind, { types }]) =>
        types.includes(t) || (otherKindTypes[kind] ?? []).includes(t) || (kind === 'Text' && t.startsWith('text/')),
    )
    .map(([kind]) => kind);
}

/** Content types the content route serves inline (D17): only these are previewed; every other file is downloaded. */
export const previewableTypes: readonly string[] = ['image/jpeg', 'image/png', 'image/webp', 'image/gif'];
