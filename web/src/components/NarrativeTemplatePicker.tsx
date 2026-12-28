// "Start from a template" on a new narrative (roadmap 2.4): the writer's own templates, those of their roles, the agency's
// and the region's (roadmap 3.11, D32; templateLabel says whose each is) for the report's offense codes, and one inserted
// into the narrative box. A template is plain text somebody typed: headings and prompts the writer replaces, never facts
// of the record. It goes in as the box's value, never as markup, and never replaces typed text
// (insertTemplate). The picker is offered only where the owner passes its offense codes (the incident report) and the
// reader holds picklist.read; with nothing to offer it shows nothing. A failed read is said, and writing goes on.
import { useState, type RefObject } from 'react';
import { useQuery } from '@tanstack/react-query';
import { FileText } from 'lucide-react';
import { narrativeTemplatesForReportQuery } from '../api/narrativeTemplates';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { Button } from './Button';
import { ProblemMessage } from './ProblemMessage';
import { SelectField } from './fields';
import { insertTemplate, templateLabel } from './narrativeTemplates';
import styles from './NarrativesSection.module.css';

export interface NarrativeTemplatePickerProps {
  user: CurrentUser;
  /** The report's offense codes; the picker is offered only for an owner that has them (possibly none). */
  offenseCodes: readonly string[] | undefined;
  /** The narrative box, for the cursor. */
  contentRef: RefObject<HTMLTextAreaElement | null>;
  content: string;
  /** The new text of the box and where its cursor goes, and the kind the template names (a kind's value), if any. */
  onInsert: (content: string, caret: number, kind: string | undefined) => void;
}

export function NarrativeTemplatePicker({
  user,
  offenseCodes,
  contentRef,
  content,
  onInsert,
}: NarrativeTemplatePickerProps) {
  const mayRead = offenseCodes !== undefined && hasPermission(user, Permissions.picklistRead);
  const { data, error } = useQuery({ ...narrativeTemplatesForReportQuery(offenseCodes ?? []), enabled: mayRead });
  const [chosen, setChosen] = useState<string>();
  if (!mayRead) return null;
  if (error) return <ProblemMessage error={error} action="Could not load the narrative templates" />;
  if (!data || data.length === 0) return null;

  const template = data.find((t) => t.id === chosen);
  const insert = () => {
    if (!template) return;
    const box = contentRef.current;
    const at = insertTemplate(
      content,
      template.text,
      box?.selectionStart ?? content.length,
      box?.selectionEnd ?? content.length,
    );
    onInsert(at.content, at.caret, template.kind ?? undefined);
  };

  return (
    <div className={styles.templatePicker}>
      <SelectField
        label="Start from a template"
        description={
          content.trim() === ''
            ? 'Fills the empty narrative with headings to replace.'
            : 'Adds the headings at the cursor; what you have written stays.'
        }
        options={data.map((t) => ({ id: t.id, label: templateLabel(t) }))}
        selectedKey={chosen}
        onSelectionChange={setChosen}
        placeholder="Choose a template"
      />
      <Button variant="secondary" onPress={insert} isDisabled={!template}>
        <FileText aria-hidden="true" />
        Insert template
      </Button>
    </div>
  );
}
