import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { InstallationDeliveries, InstallationExceptionEligibility } from '../src/pages/installation-purpose-observations';
import { createScope, DataScope } from '../src/session';

const hidden = { version: 1, scope: 'installation', coverage: 'not-eligible', suppression: 'withheld',
  asOfUtc: null, expiredUndelivered: null, retainedPending: null };
const page = { ...hidden, coverage: 'durable-consumer', suppression: 'none',
  asOfUtc: '2026-01-01T00:00:00Z', expiredUndelivered: 11, retainedPending: true };
const stock = { version: 1, scope: 'installation', registry: 'stock', eligibleOperations: 0 };

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function show(response: unknown, exceptions = false) {
  vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(Response.json(response));
  const { scope } = createScope('purpose-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}>{exceptions ? <InstallationExceptionEligibility/> : <InstallationDeliveries/>}</DataScope>);
}

it('displays durable delivery status and withholds noninstallation traffic', async () => {
  show({ ...page, destination: 'private.invalid' });
  await screen.findByText('11');
  expect(screen.queryByText('private.invalid')).toBeNull();
  cleanup();
  show(hidden);
  await screen.findByText('not-eligible');
  expect(screen.queryByText('11')).toBeNull();
});

it('rejects inconsistent or unscoped delivery observations', async () => {
  for (const response of [{ ...page, scope: 'workspace' }, { ...page, version: 2 }, { ...page, retainedPending: null },
    { ...page, asOfUtc: 'unknown' }, { ...page, expiredUndelivered: -1 }, { ...hidden, expiredUndelivered: 0 },
    { ...hidden, asOfUtc: page.asOfUtc }, { ...hidden, retainedPending: false }, { ...hidden, coverage: 'other' }]) {
    show(response);
    await screen.findByRole('alert');
    cleanup();
  }
});

it('shows stock exception eligibility and rejects a fabricated count', async () => {
  show(stock, true);
  await screen.findByText('0');
  cleanup();
  show({ ...stock, registry: 'pinned-stock', eligibleOperations: 1 }, true);
  await screen.findByText('1');
  cleanup();
  for (const response of [{ ...stock, version: 2 }, { ...stock, scope: 'workspace' }, { ...stock, registry: 'other' },
    { ...stock, eligibleOperations: -1 }, { ...stock, eligibleOperations: 129 }, { ...stock, eligibleOperations: 1 }]) {
    show(response, true);
    await screen.findByRole('alert');
    cleanup();
  }
});
