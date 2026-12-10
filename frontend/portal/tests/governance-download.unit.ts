import {afterEach, expect, it, vi} from 'vitest';
import {downloadGovernancePage} from '../src/pages/governance-download';
import {auditEvidence} from '../src/pages/installation-governance';

const row = {
  request:'10000000-0000-0000-0000-000000000001',rule:'DeploymentControls',outcome:'Denied',
  observedAtUtc:'2026-12-09T11:05:12Z',policyDigest:null,artifactDigest:null,
};
const page = {source:'retained-operational-events',decisions:Array(100).fill(row),hasMore:true};

afterEach(() => {
  vi.restoreAllMocks();
  vi.useRealTimers();
});

it('retains a precise cursor without a JS number conversion and rejects invalid continuations', () => {
  const nextBefore = '9007199254740999';
  expect(auditEvidence({...page,nextBefore}).nextBefore).toBe(nextBefore);
  expect(() => auditEvidence({...page,nextBefore},nextBefore)).toThrow();
  expect(() => auditEvidence({...page,nextBefore:'9223372036854775808'})).toThrow();
  expect(() => auditEvidence({...page,hasMore:false,nextBefore})).toThrow();
});

it('downloads only the redacted page and releases the temporary browser URL', async () => {
  vi.useFakeTimers();
  let payload: Blob | undefined;
  vi.spyOn(URL,'createObjectURL').mockImplementation(value => {
    payload = value as Blob;
    return 'blob:fixture';
  });
  const revoke = vi.spyOn(URL,'revokeObjectURL').mockImplementation(() => {});
  vi.spyOn(HTMLAnchorElement.prototype,'click').mockImplementation(function(this:HTMLAnchorElement) {
    expect(this.download).toBe('governance.json');
    expect(this.href).toBe('blob:fixture');
  });
  const decoded = auditEvidence({...page, decisions:[{...row,actor:'private'}], hasMore:false});
  const expected = {source:page.source,decisions:decoded.entries,hasMore:decoded.hasMore};
  downloadGovernancePage('governance.json',expected);
  expect(payload?.type).toBe('application/json');
  expect(JSON.parse(await payload!.text())).toEqual(expected);
  expect(revoke).not.toHaveBeenCalled();
  await vi.runAllTimersAsync();
  expect(revoke).toHaveBeenCalledWith('blob:fixture');
});
