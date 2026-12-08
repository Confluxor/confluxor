import tseslint from 'typescript-eslint';
export default [
  { ignores: ['dist/**', 'coverage/**', 'evidence/**', 'playwright-report/**', 'test-results/**'] },
  ...tseslint.configs.recommended,
  { files: ['**/*.{ts,tsx}'], rules: {
    'no-eval': 'error', 'no-implied-eval': 'error',
    'no-restricted-syntax': ['error', "JSXAttribute[name.name='dangerouslySetInnerHTML']",
      "MemberExpression[property.name='localStorage']", "MemberExpression[property.name='sessionStorage']"],
  } },
  { files: ['tests/**/*.ts'], rules: { 'no-restricted-syntax': 'off' } },
];
