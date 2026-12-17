// What the upload and the details dialogs check without the server (roadmap 1.8, D4, D5, D7), the file's hints (A6:
// the size and the kind, from the agency's client settings), and how a time typed on the agency's clock is sent. The
// server is the authority: each rule names what it mirrors, and a file that passes here can still be refused, with the
// server's words on its field.
import type { AgencySettings } from '../api/agency';
import { attachmentKindTypes, kindOfType, type Attachment } from '../api/attachments';
import { ApiProblem } from '../api/problems';
import { resolveLocal, toLocalInput, toOffsetIso, utcInstant } from '../time/zonedTime';
import { serverFieldKey } from './form';

/** Attachment.TitleMaxLength, DescriptionMaxLength, RemovedReasonMinLength and RemovedReasonMaxLength. */
export const attachmentLimits = { title: 120, description: 2000, reasonMin: 5, reasonMax: 500 } as const;

export type Occurrence = '' | 'earlier' | 'later';

/** The label of a file, as both dialogs edit it. `takenAt` is a `datetime-local` value on the agency's clock. */
export interface AttachmentDetailValues {
  typeCode: string;
  title: string;
  description: string;
  takenAt: string;
  /** Which of a repeated hour `takenAt` means, where the agency asks (ambiguousLocalTime Ask). */
  occurrence: Occurrence;
}

export type AttachmentField = keyof AttachmentDetailValues | 'file';
export type AttachmentErrors = Partial<Record<AttachmentField, string>>;

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;

export const emptyDetails: AttachmentDetailValues = {
  typeCode: '',
  title: '',
  description: '',
  takenAt: '',
  occurrence: '',
};

/** A file's label as stored, for the details dialog: its time on the agency's clock. */
export function detailsOf(a: Attachment, zone: string): AttachmentDetailValues {
  return {
    typeCode: a.typeCode ?? '',
    title: a.title ?? '',
    description: a.description ?? '',
    takenAt: a.takenAtUtc ? toLocalInput(utcInstant(a.takenAtUtc), zone) : '',
    occurrence: '',
  };
}

/**
 * Attachment.HasControlCharacter: control characters and the text-direction marks; a title (one line) refuses tabs,
 * line breaks and the line and paragraph separators too, which a description keeps.
 */
// eslint-disable-next-line no-control-regex
const controlCharacters = /[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069\u2028\u2029]/;
const controlCharactersMultiline =
  // eslint-disable-next-line no-control-regex
  /[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f-\u009f\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069]/;

/** Whether the time typed falls in a repeated hour the agency asks about. */
export function needsOccurrence(local: string, zone: string, modes: TimeModes): boolean {
  return Boolean(local) && resolveLocal(local, zone)?.kind === 'ambiguous' && (modes.ambiguousLocalTime ?? 'Ask') === 'Ask';
}

/** The instant the time typed means; undefined when there is none or it cannot be read. */
function takenInstant(v: AttachmentDetailValues, zone: string, modes: TimeModes) {
  const r = v.takenAt ? resolveLocal(v.takenAt, zone) : undefined;
  if (!r) return undefined;
  if (r.kind === 'exact') return { instant: r.instant, offset: r.offset };
  if (r.kind === 'nonexistent') return r.shifted;
  const pick = v.occurrence || (modes.ambiguousLocalTime === 'AssumeStandard' ? 'later' : 'earlier');
  return pick === 'later' ? r.later : r.earlier;
}

/** The time to send, with its offset ("2026-11-20T14:30:00-06:00"), or empty for none. */
export function takenAtIso(v: AttachmentDetailValues, zone: string, modes: TimeModes): string {
  const t = takenInstant(v, zone, modes);
  return t ? toOffsetIso(t.instant, t.offset) : '';
}

type DetailSettings = TimeModes & Pick<AgencySettings, 'timeZoneId' | 'attachmentTypeRequired'>;

/**
 * What AttachmentDetailRules checks that needs no server: a type where the agency requires one
 * (`attachmentTypeRequired`), a title, the lengths, no control characters, and a time neither in the future (beyond the
 * server's five minutes of a camera's clock) nor before 1900. Whether the type is in the agency's list is the server's.
 */
export function checkDetails(
  v: AttachmentDetailValues,
  settings: DetailSettings,
  now: number = Date.now(),
  /** The time as stored, on an edit: left unchanged it goes back as stored and is not checked again. */
  storedTakenAt?: string,
): AttachmentErrors {
  const zone = settings.timeZoneId;
  const modes = settings;
  const errors: AttachmentErrors = {};
  if (settings.attachmentTypeRequired && !v.typeCode) errors.typeCode = 'Choose a type for the attachment.';
  const title = v.title.trim();
  if (!title) errors.title = 'Give the attachment a title.';
  else if (title.length > attachmentLimits.title)
    errors.title = `The title cannot be longer than ${attachmentLimits.title} characters.`;
  else if (controlCharacters.test(title))
    errors.title = 'The title cannot hold tabs, line breaks, control characters or text-direction marks.';
  const description = v.description.trim();
  if (description.length > attachmentLimits.description)
    errors.description = `The description cannot be longer than ${attachmentLimits.description.toLocaleString('en-US')} characters.`;
  else if (controlCharactersMultiline.test(description))
    errors.description = 'The description cannot hold control characters or text-direction marks.';
  if (v.takenAt && v.takenAt !== storedTakenAt) {
    const r = resolveLocal(v.takenAt, zone);
    if (!r) errors.takenAt = 'Enter a date and time, or leave it empty.';
    else if (r.kind === 'nonexistent' && (modes.nonexistentLocalTime ?? 'Reject') === 'Reject')
      errors.takenAt = `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, zone).replace('T', ' ')}?`;
    else if (needsOccurrence(v.takenAt, zone, modes) && !v.occurrence)
      errors.occurrence = 'Choose which of the two times you mean.';
    else {
      const instant = takenInstant(v, zone, modes)?.instant;
      if (instant !== undefined && instant > now + 5 * 60_000)
        errors.takenAt = 'When the photo was taken or the paper signed cannot be in the future.';
      else if (instant !== undefined && instant < Date.UTC(1900, 0, 1))
        errors.takenAt = 'Check when the photo was taken or the paper signed.';
    }
  }
  return errors;
}

/** A size as people read it: "840 bytes", "12.5 KB", "3.2 MB". */
export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} ${bytes === 1 ? 'byte' : 'bytes'}`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1).replace(/\.0$/, '')} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1).replace(/\.0$/, '')} MB`;
}

/** "images and PDFs": the agency's kinds in words. */
export function kindsInWords(kinds: readonly string[]): string {
  const words = kinds.map((k) => attachmentKindTypes[k]?.label ?? k);
  if (words.length <= 1) return words[0] ?? '';
  return `${words.slice(0, -1).join(', ')} and ${words[words.length - 1]}`;
}

/**
 * The browser's hint on a file before it is sent (A6): empty, larger than the agency and the host take
 * (`attachmentMaxFileMegabytes`, the smaller of the two), or of a type no kind the agency takes has. A file whose type
 * the browser does not know is left to the server, which reads the kind from the bytes; the demo's smaller limit is the
 * server's, and its refusal says so.
 */
export function checkFile(file: File, kinds: readonly string[], maxMegabytes: number): string | undefined {
  if (file.size === 0) return 'This file is empty. Choose another.';
  if (maxMegabytes > 0 && file.size > maxMegabytes * 1024 * 1024)
    return `This file is ${formatSize(file.size)}. This agency takes files of up to ${maxMegabytes} MB.`;
  if (kinds.length === 0) return 'This agency takes no files as attachments.';
  if (file.type) {
    const kind = kindOfType(file.type);
    if (!kind || !kinds.includes(kind)) return `This agency takes ${kindsInWords(kinds)} as attachments.`;
  }
  return undefined;
}

/** The title a new file starts with: its name without the extension or folders, cut to the title's length. */
export function titleFromFileName(name: string): string {
  const base = name.replace(/^.*[\\/]/, '').replace(/\.[^.]*$/, '');
  return base.replace(new RegExp(controlCharacters.source, 'gu'), ' ').trim().slice(0, attachmentLimits.title);
}

/** The server's validation errors on their fields; anything left over (or none at all) stays a problem message. */
export function placeServerErrors(error: unknown): { placed: AttachmentErrors; rest: boolean } | undefined {
  if (!(error instanceof ApiProblem) || !error.problem.errors) return undefined;
  const placed: AttachmentErrors = {};
  let rest = false;
  for (const [name, messages] of Object.entries(error.problem.errors)) {
    const field = serverField[serverFieldKey(name)];
    if (field) placed[field] = [placed[field], ...messages].filter(Boolean).join(' ');
    else rest = true;
  }
  return Object.keys(placed).length ? { placed, rest } : undefined;
}

/** The server's property names (AddAttachmentCommand, UpdateAttachmentDetailsCommand, the reader's parts), lower-cased. */
const serverField: Record<string, AttachmentField> = {
  upload: 'file',
  file: 'file',
  typecode: 'typeCode',
  title: 'title',
  description: 'description',
  takenatutc: 'takenAt',
  takenat: 'takenAt',
};
