// @vitest-environment jsdom
import { cleanup, render } from '@testing-library/react';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, expect, it } from 'vitest';
import { Identifier } from '../src/ui';

afterEach(cleanup);

it('never shortens a digest that a person is asked to approve', () => {
  const seal = 'ab'.repeat(32);
  const { container } = render(<Identifier value={seal}/>);
  expect(container.querySelector('.identifier')?.classList.contains('digest')).toBe(true);
  const style = readFileSync(resolve(__dirname, '../src/style.css'), 'utf8');
  expect(style).toContain('.identifier.digest>code{max-width:100%;white-space:normal;overflow-wrap:anywhere}');
});

it('keeps a record identifier short', () => {
  const { container } = render(<Identifier value="11111111-1111-4111-8111-111111111111"/>);
  expect(container.querySelector('.identifier')?.classList.contains('digest')).toBe(false);
});
