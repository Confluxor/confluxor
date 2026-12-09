import { ApiError, query, record, sameId, type Row } from '../api';
import { useAction } from '../session';
import { Facts, Feedback, Panel } from '../ui';
import { receiptStates, terminalReceipt } from './billing-reconciliation';

export function RecoveryReceiptLookup() {
  const result = useAction<Row>(false);
  return <Panel title="Confirmed recovery receipt">
    <form className="filters" onChange={result.clear} onSubmit={event => {
      event.preventDefault();
      const data = new FormData(event.currentTarget);
      const target = terminalReceipt(String(data.get('workspace')), {
        job: String(data.get('job')), dispatch: String(data.get('receipt')), version: Number(data.get('version')),
      });
      if (!target) return;
      const { workspace, job, receipt, expectedVersion } = target;
      void result.run(request => request('/api/v1/platform/recovery/receipts' +
        query({ workspace, job, receipt, version: expectedVersion }), value => {
        const r = record(value);
        if (r.version !== 1 || r.expectedVersion !== expectedVersion || !sameId(r.workspace, workspace) ||
            !sameId(r.job, job) || !sameId(r.receipt, receipt) || !receiptStates.has(String(r.state)) ||
            !Number.isFinite(Date.parse(String(r.recordedAtUtc)))) throw new ApiError(0, 'Recovery receipt could not be verified.');
        return { state: String(r.state), recordedAtUtc: String(r.recordedAtUtc), receipt };
      }));
    }}>
      {['workspace', 'job', 'receipt'].map(field => <label key={field}>{field} ID<input name={field} required maxLength={36}/></label>)}
      <label>Expected version<input name="version" type="number" required min={1}/></label>
      <button type="submit" disabled={result.busy}>Look up receipt</button>
    </form>
    <Feedback pending={result.busy} error={result.error}/>
    {result.result && <Facts data={result.result}/>}
  </Panel>;
}
