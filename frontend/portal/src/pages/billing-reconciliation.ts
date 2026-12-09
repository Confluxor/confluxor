import {createContext} from 'react';
import {ApiError,record,uuid,version,type Row} from '../api';
import type {createScope} from '../session';

export { billingGrant } from './installation-grants';
export const BillingAuthority=createContext<ReturnType<typeof createScope>['scope'] | null>(null);
export function terminalReceipt(workspace:string,selected:Row){
  if(!uuid(workspace) || !uuid(selected.job) || !uuid(selected.dispatch) || !version(selected.version) || selected.version<1)return null;
  return {version:1 as const,operation:selected.dispatch,workspace,job:selected.job,receipt:selected.dispatch,
    expectedVersion:selected.version,reason:'terminal-receipt' as const};
}
export const receiptStates=new Set(['Queued','Deferred','Leased','Dispatching','ReconciliationRequired','Completed','Cancelled','Rejected','AwaitingClarification']);
function readReceipt(raw:unknown){
  const r=record(raw);
  if((r.status!=='Applied' && r.status!=='AlreadyApplied') || typeof r.state!=='string' || !receiptStates.has(r.state))
    throw new ApiError(0,'The recorded billing outcome could not be verified.');
  return {status:r.status,state:r.state};
}
export async function settleTerminalReceipt(scope:ReturnType<typeof createScope>['scope'],intent:NonNullable<ReturnType<typeof terminalReceipt>>,workspaceSignal:AbortSignal){
  const signal=AbortSignal.any([scope.signal,workspaceSignal]);
  if(!scope.verify)throw new ApiError(403);
  await scope.verify();signal.throwIfAborted();
  return scope.request('/api/v1/platform/billing/reconciliation',readReceipt,{method:'POST',body:intent,signal});
}
