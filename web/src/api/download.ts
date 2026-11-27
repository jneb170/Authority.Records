// Files the server hands out (roadmap 1.7: a record's report as a PDF, a list as CSV). Every one is a POST with the
// antiforgery token, because each writes a row in the output log, and a list's filters go in the body, never the URL
// (OutputApiEndpoints). The file is saved as the server names it (Content-Disposition) and never kept: the blob URL is
// revoked once the browser has the file, and nothing goes to browser storage.
import { unwrap } from './client';

interface FileResult {
  data?: Blob;
  error?: unknown;
  response: Response;
}

/** A file the server sent: its bytes and the name it gave it. */
export interface DownloadedFile {
  blob: Blob;
  fileName: string;
}

/**
 * Sends the request (an `api.POST(..., { parseAs: 'blob' })`) through `unwrap`, so a refusal is the server's problem
 * (a 403, a 404, a 422 `refused` over the agency's export cap) and an expired antiforgery token is renewed once.
 */
export async function fetchFile(send: () => Promise<FileResult>, fallbackName: string): Promise<DownloadedFile> {
  let response: Response | undefined;
  const blob = await unwrap(async () => {
    const result = await send();
    response = result.response;
    return result;
  });
  return { blob, fileName: fileNameOf(response?.headers.get('Content-Disposition')) ?? fallbackName };
}

/** The file name in a Content-Disposition header: `filename*` (RFC 5987) first, then `filename`. */
export function fileNameOf(header: string | null | undefined): string | undefined {
  if (!header) return undefined;
  const extended = /filename\*\s*=\s*([^']*)'[^']*'([^;]+)/i.exec(header);
  if (extended?.[2]) {
    try {
      return decodeURIComponent(extended[2].trim());
    } catch {
      // A malformed encoding: fall back to the plain name.
    }
  }
  const plain = /filename\s*=\s*("([^"]*)"|[^;]+)/i.exec(header);
  const name = (plain?.[2] ?? plain?.[1])?.trim();
  return name || undefined;
}

/** Hands the file to the browser as a download under its name. */
export function saveFile({ blob, fileName }: DownloadedFile) {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.hidden = true;
  document.body.append(link);
  link.click();
  link.remove();
  // Revoked after the browser has started the download; revoking at once can cancel it in some browsers.
  setTimeout(() => URL.revokeObjectURL(url), 30_000);
}
