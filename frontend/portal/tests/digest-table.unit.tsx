import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { expect, it } from 'vitest';

it('keeps a full digest readable in a table column', () => {
  const style = readFileSync(resolve(__dirname, '../src/style.css'), 'utf8');
  expect(style).toContain('td .identifier.digest>code{min-width:32ch}');
});
