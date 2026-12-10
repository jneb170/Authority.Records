import js from '@eslint/js';
import jsxA11y from 'eslint-plugin-jsx-a11y';
import reactHooks from 'eslint-plugin-react-hooks';
import globals from 'globals';
import tseslint from 'typescript-eslint';

export default tseslint.config(
  { ignores: ['dist-prototypes', 'node_modules', 'src/api/schema.gen.ts', 'playwright-report', 'test-results'] },
  js.configs.recommended,
  ...tseslint.configs.strict,
  jsxA11y.flatConfigs.strict,
  { languageOptions: { globals: { ...globals.browser } } },
  {
    files: ['scripts/**', 'e2e/**', '*.config.*'],
    languageOptions: { globals: { ...globals.node, ...globals.browser } },
  },
  {
    // e2e/test.ts adds the failure report to Playwright's test; a spec that takes test or expect from
    // '@playwright/test' would fail without explaining itself in the job log. Types still come from there.
    files: ['e2e/**/*.ts'],
    ignores: ['e2e/test.ts'],
    rules: {
      '@typescript-eslint/no-restricted-imports': [
        'error',
        {
          paths: [
            {
              name: '@playwright/test',
              importNames: ['test', 'expect'],
              allowTypeImports: true,
              message: "Import test and expect from './test', which prints a failure report to the job log.",
            },
          ],
        },
      ],
    },
  },
  {
    // Every form reports its unsaved input through one hook, so a switch of agency elsewhere shows an editing tab the
    // notice instead of restarting it (classic B0, D17): useBlocker is called only inside that hook.
    files: ['src/**/*.{ts,tsx}'],
    ignores: ['src/components/useUnsavedGuard.ts'],
    rules: {
      '@typescript-eslint/no-restricted-imports': [
        'error',
        {
          paths: [
            {
              name: '@tanstack/react-router',
              importNames: ['useBlocker'],
              message: "Use useUnsavedGuard (components/useUnsavedGuard.ts): it reports the form's unsaved input too.",
            },
          ],
        },
      ],
    },
  },
  {
    plugins: { 'react-hooks': reactHooks },
    rules: { ...reactHooks.configs.recommended.rules },
  },
);
