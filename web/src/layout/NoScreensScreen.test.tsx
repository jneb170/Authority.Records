// /app for a user who can read none of its screens (a Super user, who holds no agency's permissions): it points at the
// menu, whose entries open the classic pages, never at the site's root, which redirects back here (classic retirement
// A1b) or, for a Super user, to the Super pages.
import { render, screen } from '@testing-library/react';
import { NoScreensScreen } from './NoScreensScreen';

describe('NoScreensScreen', () => {
  it('says where the user works and points at the menu, with no link to the site root', () => {
    render(<NoScreensScreen />);
    expect(screen.getByRole('heading', { level: 1, name: 'Nothing here for your role yet' })).toBeInTheDocument();
    expect(screen.getByText('Open them from the menu.')).toBeInTheDocument();
    expect(screen.queryAllByRole('link')).toEqual([]);
  });
});
