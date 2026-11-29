import { render, screen } from '@testing-library/react';
import { ApiProblem } from '../api/problems';
import { ProblemMessage } from './ProblemMessage';

it('shows a module switched off for the agency as the server words it', () => {
  const problem = new ApiProblem(403, {
    status: 403,
    code: 'module-switched-off',
    title: 'Module switched off',
    detail: 'Cases is switched off for this agency, because it needs Incidents, which is switched off.',
  });
  render(<ProblemMessage error={problem} action="Could not open the case" />);
  expect(screen.getByRole('alert')).toHaveTextContent('Switched off for this agency');
  expect(screen.getByRole('alert')).toHaveTextContent(
    'Cases is switched off for this agency, because it needs Incidents, which is switched off.',
  );
});
