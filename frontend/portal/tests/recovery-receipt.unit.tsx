import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { RecoveryReceiptLookup } from '../src/pages/recovery-receipt';
import { createScope, DataScope } from '../src/session';

const workspace = '10000000-0000-4000-8000-000000000001';
const job = '20000000-0000-4000-8000-000000000001';
const receipt = '30000000-0000-4000-8000-000000000001';
const record = { version: 1, workspace, job, receipt, expectedVersion: 20, state: 'Completed', recordedAtUtc: '2026-01-01T00:00:00Z' };

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function lookUp() {
  const { scope } = createScope('recovery-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><RecoveryReceiptLookup/></DataScope>);
  for (const [label, value] of [['workspace ID', workspace], ['job ID', job], ['receipt ID', receipt], ['Expected version', '20']])
    fireEvent.change(screen.getByLabelText(label!), { target: { value } });
  fireEvent.click(screen.getByRole('button', { name: 'Look up receipt' }));
}

it('retrieves the exact terminal receipt without enabling settlement', async () => {
  let requested: URL | undefined;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    requested = new URL(String(input));
    return Response.json(record);
  });
  lookUp();
  await screen.findByText('Completed');
  expect(requested?.pathname).toBe('/api/v1/platform/recovery/receipts');
  expect(Object.fromEntries(requested!.searchParams)).toEqual({ workspace, job, receipt, version: '20' });
});

it('withholds a mismatched or withdrawn recovery receipt', async () => {
  const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(Response.json({ ...record, expectedVersion: 19 }));
  lookUp();
  await screen.findByText('Recovery receipt could not be verified.');
  request.mockResolvedValueOnce(new Response(null, { status: 404 }));
  fireEvent.click(screen.getByRole('button', { name: 'Look up receipt' }));
  await screen.findByRole('alert');
  expect(screen.queryByText('Completed')).toBeNull();
});
