// Loads a boundary file as a draft: shapes from mapping software (GeoJSON) or a table of address ranges (CSV). A GeoJSON file is looked into
// first, so that the property holding each area's code is chosen from those it has. Nothing is in force until the draft is put in force.
import { useRef, useState, type FormEvent } from 'react';
import { ApiProblem } from '../../api/problems';
import { formatSize } from '../../components/attachmentForm';
import { Button } from '../../components/Button';
import { FileField, SelectField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useIsOpen } from '../../components/useIsOpen';
import { loadBoundaries, type AreaFileProblem, type AreaImport, type AreaLayer } from './api';
import {
  boundaryFileTypes,
  fileProblem,
  formatOf,
  likelyProperties,
  propertyLabel,
  readProperties,
  type FileProperty,
} from './boundaryFile';
import { FileProblems } from './FileProblems';
import { placeErrors, type FieldErrors } from './formErrors';
import { kindLabel } from './versions';
import styles from './geofile.module.css';

type Field = 'file' | 'effectiveOn' | 'code' | 'name' | 'parent';
const none = '-';
const serverFields: Record<string, Field> = {
  file: 'file',
  upload: 'file',
  filename: 'file',
  content: 'file',
  format: 'file',
  effectiveon: 'effectiveOn',
  codeproperty: 'code',
  nameproperty: 'name',
  parentcodeproperty: 'parent',
};

/** The features or lines a file was refused for (422 `area.import-refused`), which only this route answers with. */
const refusedOf = (error: unknown): AreaFileProblem[] =>
  error instanceof ApiProblem && error.code === 'area.import-refused'
    ? (((error.problem as { problems?: unknown }).problems as AreaFileProblem[] | undefined) ?? [])
    : [];

const areaWord = (layer: AreaLayer) => (layer.kind === 'Other' ? 'area' : kindLabel(layer.kind).toLowerCase());

export function LoadBoundariesDialog({
  layer,
  parent,
  onCancel,
  onRefused,
  onLoaded,
}: {
  layer: AreaLayer;
  /** The layer it is within, whose codes a file may give. */
  parent: AreaLayer | undefined;
  onCancel: () => void;
  onRefused: () => void;
  onLoaded: (loaded: AreaImport, isOpen: boolean) => void;
}) {
  const [file, setFile] = useState<File>();
  const [properties, setProperties] = useState<FileProperty[]>();
  const [reading, setReading] = useState(false);
  const [effectiveOn, setEffectiveOn] = useState('');
  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [parentCode, setParentCode] = useState('');
  const [errors, setErrors] = useState<FieldErrors<Field>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const isOpen = useIsOpen();
  const upload = useRef<AbortController>(undefined);
  const latest = useRef<File>(undefined);
  const format = file && formatOf(file);
  const area = areaWord(layer);

  const choose = async (chosen: File) => {
    latest.current = chosen;
    setFile(chosen);
    setProblem(undefined);
    setErrors({ file: fileProblem(chosen) } as FieldErrors<Field>);
    setProperties(undefined);
    setCode('');
    setName('');
    setParentCode('');
    if (fileProblem(chosen) || formatOf(chosen) !== 'GeoJson') return;
    setReading(true);
    const found = await readProperties(chosen);
    // Another file was chosen while this one was read.
    if (latest.current !== chosen) return;
    const likely = found && likelyProperties(found, parent !== undefined);
    setProperties(found);
    setCode(likely?.code ?? '');
    setName(likely?.name ?? '');
    setParentCode(likely?.parent ?? '');
    setReading(false);
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending || reading) return;
    const found: typeof errors = {};
    const wrong = file ? fileProblem(file) : 'Choose the file.';
    if (wrong) found.file = wrong;
    if (!effectiveOn) found.effectiveOn = 'Give the first day the boundaries apply to.';
    if (format === 'GeoJson' && !code.trim()) found.code = `Choose what holds each ${area}'s code.`;
    setErrors(found);
    setProblem(undefined);
    if (!file || !format || Object.keys(found).length > 0) return;
    setSending(true);
    upload.current = new AbortController();
    try {
      const names =
        format === 'GeoJson'
          ? { codeProperty: code.trim(), nameProperty: name.trim(), parentCodeProperty: parentCode.trim() }
          : {};
      const loaded = await loadBoundaries(layer.id, { file, format, effectiveOn, ...names }, upload.current.signal);
      onLoaded(loaded, isOpen.current);
    } catch (e) {
      const placed = placeErrors<Field>(e, serverFields);
      setErrors(placed.errors);
      if (!placed.isPlaced) setProblem(e);
      onRefused();
    } finally {
      setSending(false);
    }
  };

  const property = (
    field: Field,
    label: string,
    value: string,
    onChange: (value: string) => void,
    options: { isRequired?: boolean; help?: string } = {},
  ) => {
    const error = errors[field];
    const common = { label, ...options, ...(error !== undefined && { error }) };
    return properties ? (
      <SelectField
        {...common}
        placeholder="Choose…"
        options={[
          ...(options.isRequired ? [] : [{ id: none, label: 'Not in the file' }]),
          ...properties.map((p) => ({ id: p.name, label: propertyLabel(p) })),
        ]}
        selectedKey={value || (options.isRequired ? '' : none)}
        onSelectionChange={(key) => onChange(key === none ? '' : key)}
      />
    ) : (
      <TextField {...common} mono maxLength={100} spellCheck={false} value={value} onChange={onChange} />
    );
  };
  const refused = refusedOf(problem);

  return (
    <FormDialog
      isOpen
      title={`Load boundaries for ${layer.name}`}
      onCancel={() => {
        upload.current?.abort();
        onCancel();
      }}
    >
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Nothing was loaded" />}
        {refused.length > 0 && format && <FileProblems problems={refused} total={refused.length} format={format} />}
        <FileField
          label="File"
          isRequired
          focusOnOpen
          acceptedFileTypes={boundaryFileTypes}
          file={file}
          onChange={(chosen) => void choose(chosen)}
          describeFile={(f) => `${f.name}, ${formatSize(f.size)}`}
          isDisabled={sending}
          description="Shapes as GeoJSON, or a table of address ranges as CSV."
          help="A table has the columns StreetName, FromNumber, ToNumber, Side (Odd, Even or Both), AreaCode and City or Zip. It may also have PreDirection, StreetType, PostDirection, AreaName and ParentCode."
          {...(errors.file !== undefined && { error: errors.file })}
        />
        <TextField
          label="First day they apply"
          type="date"
          isRequired
          help="Reports of that day and later get these areas; a layer's first boundaries also give older ones theirs. A day in the past is fine."
          value={effectiveOn}
          onChange={setEffectiveOn}
          error={errors.effectiveOn}
        />
        {reading && <p role="status">Looking at the file…</p>}
        {format === 'GeoJson' && !reading && !errors.file && (
          <>
            {property('code', `Each ${area}'s code`, code, setCode, {
              isRequired: true,
              help: 'The property of the file that holds the number or letters officers use, another for each area.',
            })}
            {property('name', `Each ${area}'s name`, name, setName)}
            {parent &&
              property(
                'parent',
                `The code of the ${parent.kind === 'Other' ? 'larger area' : areaWord(parent)} it is in`,
                parentCode,
                setParentCode,
              )}
          </>
        )}
        <div className={styles.dialogActions}>
          <Button
            variant="quiet"
            onPress={() => {
              upload.current?.abort();
              onCancel();
            }}
          >
            Cancel
          </Button>
          <Button variant="primary" type="submit" isPending={sending} isDisabled={reading}>
            Load as a draft
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
