import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
// @ts-expect-error plain Node tool without type declarations
import { catalogForms, checkParity } from '../tools/cli-parity.mjs';

const read = (path: string) => readFileSync(resolve(process.cwd(), '../..', path), 'utf8');
const source = read('tools/ConfluxorCli/CommandHelp.cs');
const register = JSON.parse(read('docs/frontend/v06.1/acceptance.json'));
const matrix = () => JSON.parse(read('docs/frontend/v06.1/cli-parity-matrix.json'));
const find = (value: ReturnType<typeof matrix>, command: string) => value.commands.find((row: { command: string }) => row.command === command);

describe('CLI and portal parity matrix', () => {
  it('accounts for every CLI command form', () => {
    expect(checkParity(source, matrix(), register)).toEqual([]);
  });

  it('flags a new CLI command that has no matrix row', () => {
    const changed = source.replace(/const string Catalog\s*=\s*"""\r?\n/, '$&        sample new-command|R|-||Sample.\n');
    expect(catalogForms(changed)).toHaveLength(catalogForms(source).length + 1);
    expect(checkParity(changed, matrix(), register)).toEqual(['command missing from matrix: sample new-command']);
  });

  it('flags an unknown capability', () => {
    const value = matrix();
    find(value, 'balance').capabilities = ['missing.capability'];
    expect(checkParity(source, value, register)).toEqual(['unknown capability missing.capability: balance']);
  });

  it('flags a CLI-only command without a rationale or owner decision', () => {
    const value = matrix();
    const row = find(value, 'issuer-check');
    delete row.note;
    delete row.decision;
    expect(checkParity(source, value, register)).toHaveLength(2);
  });

  it('flags a removed or stale matrix row', () => {
    const value = matrix();
    find(value, 'balance').command = 'balance old';
    expect(checkParity(source, value, register)).toEqual(['command missing from matrix: balance', 'matrix row not in CLI catalog: balance old']);
  });
});
