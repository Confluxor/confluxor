// Fails when a CLI command form is not accounted for in the portal parity matrix.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const statuses = ['portal', 'partial', 'missing', 'cli-only', 'session'];
// CLI-only exceptions the owner approved on issue #44. A new one needs a new owner decision.
const approvedCliOnly = new Map([
  ['issuer-check', 'Owner, 28 December 2026 (issue #44)'],
  ['run export-intent', 'Owner, 28 December 2026 (issue #44)'],
  ['platform qualification start', 'Owner, 30 December 2026 (issue #44)'],
  ['platform qualification status', 'Owner, 30 December 2026 (issue #44)'],
]);
const filled = (value) => typeof value === 'string' && value.trim() !== '';

export function catalogForms(source) {
  const block = /const string Catalog\s*=\s*"""([\s\S]*?)"""/.exec(source);
  if (!block) throw new Error('CLI catalog not found');
  const expand = (path) => {
    const group = /\{([^}]*)\}/.exec(path);
    return group ? group[1].split(',').flatMap((choice) => expand(path.replace(group[0], choice))) : [path];
  };
  return block[1].split(/\r?\n/).map((line) => line.trim()).filter(Boolean).flatMap((line) => {
    const [path, kind, , operands = ''] = line.split('|');
    if (!/^[RWEIXSTL]$/.test(kind ?? '')) throw new Error(`Unreadable catalog row: ${line}`);
    return expand(path).map((command) => ({ command, kind, operands }));
  });
}

export function checkParity(source, matrix, register) {
  const key = (row) => `${row.command} ${row.operands}`.trim();
  const forms = catalogForms(source);
  const known = new Map(register.capabilities.map((item) => [item.id, item.status]));
  const listed = new Set();
  const errors = [];
  const kinds = new Map(forms.map((form) => [key(form), form.kind]));
  for (const row of matrix.commands) {
    const name = key(row);
    if (listed.has(name)) errors.push(`duplicate matrix row: ${name}`);
    listed.add(name);
    if (kinds.has(name) && row.kind !== kinds.get(name)) errors.push(`kind differs from CLI catalog (${kinds.get(name)}): ${name}`);
    for (const field of ['role', 'api']) if (!filled(row[field])) errors.push(`${field} required: ${name}`);
    if (row.status === 'portal' && !filled(row.portal)) errors.push(`portal path required: ${name}`);
    if (row.api?.includes('...')) errors.push(`incomplete API route: ${name}`);
    if (!statuses.includes(row.status)) errors.push(`unknown status: ${name}`);
    for (const id of row.capabilities) if (!known.has(id)) errors.push(`unknown capability ${id}: ${name}`);
    if (row.status === 'portal' && row.capabilities.length > 0 && row.capabilities.every((id) => known.get(id) === 'api-only')) errors.push(`portal row maps only to api-only capabilities: ${name}`);
    if ((row.status !== 'portal' || row.capabilities.length === 0) && !filled(row.note)) errors.push(`note required: ${name}`);
    if (row.status === 'cli-only' && (!approvedCliOnly.has(row.command) || row.decision !== approvedCliOnly.get(row.command))) errors.push(`approved owner decision required: ${name}`);
  }
  const expected = new Set(forms.map(key));
  for (const name of expected) if (!listed.has(name)) errors.push(`command missing from matrix: ${name}`);
  for (const name of listed) if (!expected.has(name)) errors.push(`matrix row not in CLI catalog: ${name}`);
  return errors;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const root = resolve(fileURLToPath(new URL('.', import.meta.url)), '../../..');
  const read = (path) => readFileSync(resolve(root, path), 'utf8');
  const matrix = JSON.parse(read('docs/frontend/v06.1/cli-parity-matrix.json'));
  const errors = checkParity(read('tools/ConfluxorCli/CommandHelp.cs'), matrix, JSON.parse(read('docs/frontend/v06.1/acceptance.json')));
  if (errors.length) { console.error(errors.join('\n')); process.exit(1); }
  const count = (status) => matrix.commands.filter((row) => row.status === status).length;
  console.log(`CLI parity: ${matrix.commands.length} command forms; ${statuses.map((s) => `${s} ${count(s)}`).join(', ')}; without capability ${matrix.commands.filter((r) => r.status === 'portal' && !r.capabilities.length).length}`);
}
