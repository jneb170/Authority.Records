import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import '../theme/fonts';
import '../theme/tokens.css';
import '../theme/global.css';
import { PrototypeFrame } from './PrototypeFrame';
import { IncidentFormPrototype } from './IncidentFormPrototype';
import { IncidentListPrototype } from './IncidentListPrototype';

// prototypes.html?direction=night|casefile|field&theme=light|dark&screen=list|form&density=compact
const params = new URLSearchParams(window.location.search);
const directions = ['night', 'casefile', 'field'];
const direction = directions.includes(params.get('direction') ?? '') ? (params.get('direction') as string) : 'night';
const screen = params.get('screen') ?? 'list';
const root = document.documentElement;
root.dataset.direction = direction;
root.dataset.theme =
  params.get('theme') ?? (window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
if (params.get('density')) root.dataset.density = params.get('density') ?? '';
document.title = `${screen === 'form' ? 'Incident 2026-004512' : 'Incidents'} — Authority Records`;

const container = document.getElementById('root');
if (!container) throw new Error('No #root element');
createRoot(container).render(
  <StrictMode>
    <PrototypeFrame>{screen === 'form' ? <IncidentFormPrototype /> : <IncidentListPrototype />}</PrototypeFrame>
  </StrictMode>,
);
