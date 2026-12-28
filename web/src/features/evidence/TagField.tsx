// The evidence tag fields (roadmap 1.11, D3, acceptance criterion "a keyboard-wedge scanner works on every tag field"). A
// wedge types the barcode's text and Enter, exactly as a person does, so one field serves both: Enter ends each tag and never
// submits the form around it. A location's label (LOC: and its code) scanned into a list field sets the location instead,
// where the screen takes one. A pasted list (one tag a line) is read whole, since a one-line box would drop its line breaks.
import { useState, type ReactNode } from 'react';
import type React from 'react';
import { TextField } from '../../components/fields';
import { readScan, readScans, type Scan } from './tagInput';

/** A scan that was read: a tag, or a location's label. */
export type ReadableScan = Exclude<Scan, { kind: 'invalid' }>;

export interface TagScanFieldProps {
  label: string;
  description?: ReactNode;
  /** What the field is for, behind the (i) beside the label. */
  help?: ReactNode;
  /** The tags read, upper-cased, in the order scanned. */
  onTags?: ((tags: string[]) => void) | undefined;
  /** A location label's code; without it, a label scanned here is refused with a word on where it goes. */
  onLocation?: ((code: string) => void) | undefined;
  /**
   * In place of `onTags` and `onLocation`: the tags and labels read in one order, for a screen where a tag belongs to the label
   * scanned before it (a pasted list can hold several shelves). Such a screen records at once, so what could not be read is said
   * and taken out of the box: left there, it would be joined to the next scan and make a tag nobody scanned.
   */
  onScans?: ((scans: ReadableScan[]) => void) | undefined;
  /** What the field says, besides its own message about what it could not read (a tag the server does not know). */
  error?: string | undefined;
  id?: string;
  inputRef?: React.Ref<HTMLInputElement & HTMLTextAreaElement>;
  isDisabled?: boolean;
  className?: string;
}

/** Scan or type tags, Enter after each: the scan station's field, and any other list of tags. */
export function TagScanField({
  label,
  description,
  help,
  onTags,
  onLocation,
  onScans,
  error,
  id,
  inputRef,
  isDisabled,
  className,
}: TagScanFieldProps) {
  const [text, setText] = useState('');
  const [unread, setUnread] = useState<string>();

  const take = (raw: string) => {
    const scans = readScans(raw);
    const tags = scans.flatMap((s) => (s.kind === 'tag' ? [s.tag] : []));
    const labels = scans.flatMap((s) => (s.kind === 'location' ? [s.code] : []));
    const invalid = scans.filter((s): s is Extract<Scan, { kind: 'invalid' }> => s.kind === 'invalid');
    const problems = invalid.map((s) => s.message);
    if (labels.length > 0 && !onLocation && !onScans)
      problems.push(`LOC:${labels[labels.length - 1]} is a location label: scan tags here.`);
    if (onScans) {
      const readable = scans.filter((s): s is ReadableScan => s.kind !== 'invalid');
      if (readable.length > 0) onScans(readable);
    } else {
      if (tags.length > 0) onTags?.(tags);
      const last = labels[labels.length - 1];
      if (onLocation && last !== undefined) onLocation(last);
    }
    setUnread(problems.length > 0 ? problems.join(' ') : undefined);
    // What could not be read stays in the box, to be corrected; everything read is taken out.
    setText(onScans ? '' : invalid.map((s) => s.text).join(' '));
  };

  return (
    <TextField
      label={label}
      description={description}
      help={help}
      id={id}
      inputRef={inputRef}
      className={className}
      isDisabled={isDisabled}
      value={text}
      onChange={(v) => {
        setText(v);
        // Where the box was emptied, the message stays until the next scan is read: a scanner types over it at once.
        if (unread && !onScans) setUnread(undefined);
      }}
      error={unread ?? error}
      mono
      autoCapitalize="characters"
      spellCheck={false}
      enterKeyHint="enter"
      onKeyDown={(e) => {
        if (e.key === 'Enter') {
          // Ends the tag: read it, and never submit the form the field is in.
          e.preventDefault();
          take(text);
        } else e.continuePropagation();
      }}
      onPaste={(e) => {
        const pasted = e.clipboardData.getData('text');
        if (/[\r\n]/.test(pasted)) {
          e.preventDefault();
          take(`${text} ${pasted}`);
        }
      }}
    />
  );
}

export interface TagFieldProps {
  label: string;
  description?: ReactNode;
  /** What the field is for, behind the (i) beside the label. */
  help?: ReactNode;
  value: string;
  onChange: (value: string) => void;
  error?: string | undefined;
  isRequired?: boolean;
  id?: string;
  inputRef?: React.Ref<HTMLInputElement & HTMLTextAreaElement>;
}

/**
 * One tag (the number on a pre-numbered bag at intake): Enter reads it as a tag, upper-cased, and keeps it in the box; it
 * never submits the form. A label or a value that is no tag is said at once, so the scan can be repeated.
 */
export function TagField({
  label,
  description,
  help,
  value,
  onChange,
  error,
  isRequired,
  id,
  inputRef,
}: TagFieldProps) {
  const [unread, setUnread] = useState<string>();
  const read = () => {
    const scan = readScan(value);
    if (!scan) return setUnread(undefined);
    if (scan.kind === 'tag') {
      onChange(scan.tag);
      setUnread(undefined);
    } else
      setUnread(scan.kind === 'location' ? `LOC:${scan.code} is a location label: scan the bag’s tag.` : scan.message);
  };
  return (
    <TextField
      label={label}
      description={description}
      help={help}
      id={id}
      inputRef={inputRef}
      isRequired={isRequired}
      value={value}
      onChange={(v) => {
        onChange(v);
        if (unread) setUnread(undefined);
      }}
      onBlur={read}
      error={unread ?? error}
      maxLength={60}
      mono
      autoCapitalize="characters"
      spellCheck={false}
      onKeyDown={(e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          read();
        } else e.continuePropagation();
      }}
    />
  );
}
