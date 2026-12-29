import tseslint from 'typescript-eslint';
export default [
  { ignores: ['dist/**', 'coverage/**', 'evidence/**', 'playwright-report/**', 'test-results/**'] },
  ...tseslint.configs.recommended,
  { files: ['**/*.{ts,tsx}'], rules: {
    'no-eval': 'error', 'no-implied-eval': 'error',
    'no-restricted-syntax': ['error', "JSXAttribute[name.name='dangerouslySetInnerHTML']",
      "Identifier[name='localStorage']", "Identifier[name='sessionStorage']"],
  } },
  { files: ['tests/**/*.{ts,tsx}'], rules: { 'no-restricted-syntax': 'off' } },
];
