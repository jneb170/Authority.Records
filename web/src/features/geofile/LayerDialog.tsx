// Adds a layer of areas (the agency's beats, its districts) or changes one: what kind, its name, what it lies within and whether what the agency
// publishes may be broken down by it. Its boundaries are loaded on its own page.
import { useState, type FormEvent } from 'react';
import { areaKindLabels } from '../../api/areaText';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useIsOpen } from '../../components/useIsOpen';
import { createAreaLayer, updateAreaLayer, type AreaLayer } from './api';
import { placeErrors, type FieldErrors } from './formErrors';
import { possibleParents } from './versions';
import styles from './geofile.module.css';

type Field = 'kind' | 'name' | 'parent';
/** No layer's id is spelt so. */
const none = '-';
/** AreaLayer.NameMaxLength. */
const nameMaxLength = 100;

export function LayerDialog({
  layer,
  layers,
  onCancel,
  onRefused,
  onSaved,
}: {
  /** The layer to change; none to add one. */
  layer?: AreaLayer | undefined;
  layers: readonly AreaLayer[];
  onCancel: () => void;
  /** What is shown may be out of date: another administrator changed it. */
  onRefused: () => void;
  /** `isOpen` is false for an answer that came after the window was cancelled. */
  onSaved: (saved: AreaLayer, isOpen: boolean) => void;
}) {
  const [kind, setKind] = useState(layer?.kind ?? (layers.some((l) => l.kind === 'Beat') ? '' : 'Beat'));
  const [name, setName] = useState(layer?.name ?? '');
  const [parent, setParent] = useState(layer?.parentLayerId ?? none);
  const [isPublic, setIsPublic] = useState(layer?.usableInPublicOutputs ?? false);
  // What the fields were filled from: the list may be read again meanwhile, and a save with the newer version would undo another's change.
  const [opened] = useState(layer);
  const [errors, setErrors] = useState<FieldErrors<Field>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const isOpen = useIsOpen();
  const parents = possibleParents(layers, layer);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found: typeof errors = {};
    if (!kind) found.kind = 'Choose what the areas are.';
    if (!name.trim()) found.name = 'Give the layer a name.';
    setErrors(found);
    setProblem(undefined);
    if (Object.keys(found).length > 0) return;
    setSending(true);
    try {
      const body = {
        kind,
        name: name.trim(),
        parentLayerId: parent === none ? null : parent,
        usableInPublicOutputs: isPublic,
      };
      const saved = opened
        ? await updateAreaLayer(opened.id, { ...body, version: opened.version })
        : await createAreaLayer(body);
      onSaved(saved, isOpen.current);
    } catch (e) {
      const placed = placeErrors<Field>(
        e,
        { kind: 'kind', name: 'name', parentlayerid: 'parent' },
        {
          'area-layer.kind': 'kind',
          'area-layer.name': 'name',
          'area-layer.name-taken': 'name',
          'area-layer.parent': 'parent',
        },
      );
      setErrors(placed.errors);
      if (!placed.isPlaced) setProblem(e);
      onRefused();
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog isOpen title={layer ? `Change ${layer.name}` : 'New layer'} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && (
          <ProblemMessage error={problem} action={layer ? 'Could not change the layer' : 'Could not add the layer'} />
        )}
        <SelectField
          label="What the areas are"
          isRequired
          placeholder="Choose…"
          options={Object.entries(areaKindLabels).map(([id, label]) => ({ id, label }))}
          selectedKey={kind}
          onSelectionChange={setKind}
          error={errors.kind}
        />
        <TextField
          label="Name"
          isRequired
          help="What your agency calls them together, as a report's rows will: Patrol beats."
          placeholder="Patrol beats"
          maxLength={nameMaxLength}
          value={name}
          onChange={setName}
          error={errors.name}
        />
        {parents.length > 0 && (
          <SelectField
            label="Within"
            help="The larger areas that hold these, as districts hold beats."
            options={[{ id: none, label: 'Nothing larger' }, ...parents.map((l) => ({ id: l.id, label: l.name }))]}
            selectedKey={parent}
            onSelectionChange={setParent}
            error={errors.parent}
          />
        )}
        <CheckboxField
          label="May be used in what the agency publishes"
          help="Blotters and public statistics can then give the area in place of the ZIP code. The agency's settings choose which."
          description="Only where each area is large enough that it points to no single home."
          isSelected={isPublic}
          onChange={setIsPublic}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            {layer ? 'Save' : 'Add layer'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
