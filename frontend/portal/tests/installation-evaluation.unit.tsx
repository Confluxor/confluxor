import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { evaluationPage, InstallationDrift, InstallationQuality } from '../src/pages/installation-evaluation';
import { createScope, DataScope } from '../src/session';

const now = '2026-01-01T00:00:05Z';
const point = { metric: 'VerificationPassRate', coverage: 'current', evaluatedAtUtc: '2026-01-01T00:00:00Z',
  value: 0.8, samples: 5, classification: null };
const page = { version: 1, scope: 'installation-purpose', view: 'quality', coverage: 'enrolled', asOfUtc: now, series: [point] };
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('renders enrolled quality and withheld drift without inferring zero', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => Response.json(String(input).endsWith('/quality')
    ? page : { ...page, view: 'drift', coverage: 'withheld', series: [] }));
  const { scope } = createScope('evaluation-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><InstallationQuality/><InstallationDrift/></DataScope>);
  await screen.findByText('0.8');
  await screen.findByText('withheld');
  expect(screen.getAllByRole('table')).toHaveLength(1);
});

it('rejects cross-scope, substituted metric, stale value and fabricated cohort evidence', () => {
  for (const change of [{ version: 0 }, { scope: 'tenant' }, { view: 'drift' }, { asOfUtc: null },
    { coverage: 'withheld' }, { series: [point, point] }, { series: [{ ...point, metric: 'TenantQuality' }] },
    { series: [{ ...point, coverage: 'stale' }] }, { series: [{ ...point, samples: 4 }] },
    { series: [{ ...point, samples: null }] }, { series: [{ ...point, classification: 'NormalVariation' }] },
    { series: [{ ...point, value: 2 }] }, { series: [{ ...point, evaluatedAtUtc: '2026-02-01T00:00:00Z' }] }])
    expect(() => evaluationPage({ ...page, ...change }, 'quality')).toThrow();
});

it('checks drift evidence classification and preserves explicit insufficient coverage', () => {
  const drift = { ...page, view: 'drift' };
  const comparable = { ...point, metric: 'MeanLatencyMs', value: null, classification: 'PossibleDrift' };
  expect(evaluationPage({ ...drift, series: [comparable] }, 'drift').points[0]?.result).toBe('PossibleDrift');
  const suppressed = { ...comparable, coverage: 'insufficient-evidence', evaluatedAtUtc: null, samples: null, classification: null };
  expect(evaluationPage({ ...drift, series: [suppressed] }, 'drift').points[0]?.result).toBeNull();
  for (const change of [{ value: 0.5 }, { classification: null }, { classification: 'Badge' }])
    expect(() => evaluationPage({ ...drift, series: [{ ...comparable, ...change }] }, 'drift')).toThrow();
});
