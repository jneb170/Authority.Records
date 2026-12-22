// The form for the notice for every agency: its values, its checks and the instant it sends. The time is entered in UTC,
// the clock a release is planned on: Super works in no agency, so no agency's time zone applies.
import { z } from 'zod';
import { hasPassed, type InstallationNotice } from '../../layout/maintenanceNotice';
import { isPartialDateTime } from '../../time/typedTime';
import { toLocalInput, utcInstant } from '../../time/zonedTime';

/** ConfigurationKeys.MaxMaintenanceNoticeLength, the same as an agency's own notice. */
export const maxMessageLength = 300;

export const noticeSchema = z.object({
  message: z
    .string()
    .trim()
    .min(1, 'Write the message.')
    .max(maxMessageLength, `Write at most ${maxMessageLength} characters.`),
  at: z.string().superRefine((at, ctx) => {
    if (!at) ctx.addIssue({ code: 'custom', message: 'Enter the date and time the maintenance begins.' });
    else if (isPartialDateTime(at)) ctx.addIssue({ code: 'custom', message: 'Enter both a date and a time.' });
    else if (utcInstant(at) <= Date.now())
      ctx.addIssue({ code: 'custom', message: 'Choose a time still to come: the notice shows until then.' });
  }),
  // Never shown: the notice the form began from, null for none. The server refuses to replace any other one.
  expectedVersion: z.string().nullable(),
});
export type NoticeFormValues = z.infer<typeof noticeSchema>;

export const noticeLabels = { message: 'Message', at: 'Maintenance begins (UTC)' } as const;

/** The server's names for the fields (SetInstallationNoticeCommand). */
export const noticeServerFields: Partial<Record<string, keyof NoticeFormValues>> = { message: 'message', atutc: 'at' };

/** The notice there now, to change; a blank form when there is none or its time has passed. */
export const noticeValues = (notice: InstallationNotice | null): NoticeFormValues => ({
  ...(notice && !hasPassed(notice)
    ? { message: notice.message, at: toLocalInput(utcInstant(notice.atUtc), 'UTC') }
    : { message: '', at: '' }),
  expectedVersion: notice?.version ?? null,
});

/** "2027-01-05T06:00" on the UTC clock, as the API takes it. */
export const toUtcInstantText = (at: string) => `${at}:00Z`;
