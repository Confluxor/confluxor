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

  it.each(['pending', '   ', 'Owner, 1 January 2027 (issue #44)'])('rejects the CLI-only decision "%s"', (decision) => {
    const value = matrix();
    find(value, 'issuer-check').decision = decision;
    expect(checkParity(source, value, register)).toEqual(['approved owner decision required: issuer-check REGISTRATION ISSUER_CA?']);
  });

  it('rejects a CLI-only exception the owner did not approve', () => {
    const value = matrix();
    Object.assign(find(value, 'balance'), { status: 'cli-only', decision: 'pending', note: 'Not approved.' });
    expect(checkParity(source, value, register)).toEqual(['approved owner decision required: balance']);
  });

  it('rejects a whitespace-only rationale', () => {
    const value = matrix();
    find(value, 'issuer-check').note = '   ';
    expect(checkParity(source, value, register)).toEqual(['note required: issuer-check REGISTRATION ISSUER_CA?']);
  });

  it('flags a write command recorded as a read', () => {
    const value = matrix();
    find(value, 'platform maintenance begin').kind = 'R';
    expect(checkParity(source, value, register)).toEqual(['kind differs from CLI catalog (W): platform maintenance begin OPERATION MAINTENANCE_EPOCH']);
  });

  it('rejects a blank or incomplete API route', () => {
    const value = matrix();
    find(value, 'balance').api = ' ';
    find(value, 'workspace list').api = '/session/...';
    expect(checkParity(source, value, register)).toEqual(['incomplete API route: workspace list', 'api required: balance']);
  });

  it.each([
    ['source sync', '/workspaces/{ws}/work-sources/{id}/sync'],
    ['source reconcile', '/workspaces/{ws}/work-sources/{id}/sync?reconcile=true'],
    ['platform models-receipt', '/platform/providers/{p}/models/receipt'],
    ['platform provider-config input-limits', '/platform/provider-configuration/input-limits'],
    ['platform provider-config input-limits set', '/platform/provider-configuration/input-limits'],
  ])('records the route of %s', (command, route) => {
    expect(find(matrix(), command).api).toBe(route);
  });
});
