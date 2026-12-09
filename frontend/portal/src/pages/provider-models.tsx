import { ApiError, digest, record, rows, utcTimestamp, uuid } from '../api';
import { useAction } from '../session';
import { Facts, Feedback, Table } from '../ui';

const providerId = /^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$/;
const modelId = /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/;
const invalid = () => new ApiError(0,'Provider model metadata could not be verified.');
export function modelPage(raw:unknown,provider:string) {
  const page=record(raw);
  if (!providerId.test(provider) || page.provider!==provider || typeof page.hasMore!=='boolean') throw invalid();
  const seen=new Set<string>();
  const models=rows(page.models).map(({id,model})=>{
    if(typeof id!=='string' || !modelId.test(id) || seen.has(id) || typeof model!=='string' || !modelId.test(model)) throw invalid();
    seen.add(id);return {id,model};
  });
  if(models.length>64)throw invalid();
  return {provider,models,hasMore:page.hasMore};
}
const lowercaseHash = (value: unknown): value is string => digest(value) && value === value.toLowerCase();
const invalidReceipt = () => new ApiError(0, 'Provider model discovery receipt could not be verified.');
export function modelReceipt(raw: unknown, provider: string) {
  const page = modelPage(raw, provider);
  const { version, source, observedAtUtc, expiresAtUtc, sourceRevision, pageSha256, receipt } = record(raw);
  if (version !== 1 || !utcTimestamp(observedAtUtc) || !lowercaseHash(pageSha256) || !lowercaseHash(receipt) ||
    (source !== 'approved-catalogue' && source !== 'registered-adapter')) throw invalidReceipt();
  if (source === 'approved-catalogue') {
    if (!utcTimestamp(expiresAtUtc) || !uuid(sourceRevision) || page.hasMore ||
      Date.parse(expiresAtUtc) <= Date.parse(observedAtUtc)) throw invalidReceipt();
  } else if (expiresAtUtc !== null || sourceRevision !== null) throw invalidReceipt();
  return { page, receipt: { source, observedAtUtc, expiresAtUtc, sourceRevision, pageSha256, receipt } };
}

export function ProviderModels({provider,receiptVersion}:{provider:string;receiptVersion?:1}) {
  const action=useAction<{page:ReturnType<typeof modelPage>;receipt?:ReturnType<typeof modelReceipt>['receipt']}>(false);
  if(!providerId.test(provider))return null;
  function discover(){
    const path='/api/v1/platform/providers/'+encodeURIComponent(provider)+'/models';
    void action.run(async request=>{
      if (receiptVersion !== 1) return {page:await request(path, raw=>modelPage(raw,provider),{method:'POST'})};
      const result=await request(path+'/receipt',raw=>modelReceipt(raw,provider),{method:'POST'});
      const bytes=new TextEncoder().encode(JSON.stringify(result.page));
      const hash=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)), byte=>byte.toString(16).padStart(2,'0')).join('');
      if (hash!==result.receipt.pageSha256) throw invalidReceipt();
      return result;
    });
  }
  const result=action.result;
  return <section aria-label={'Model catalog for '+provider}>
    <button type="button" disabled={action.busy} onClick={discover}>Discover models for {provider}</button>
    <Feedback error={action.error} pending={action.busy}/>
    {result && <>
      {result.page.models.length ? <Table caption={'Discovered models for '+provider} data={result.page.models}
        columns={[{key:'id',title:'Catalog ID'},{key:'model',title:'Model'}]}/> : <p>The provider returned no visible models.</p>}
      {result.page.hasMore && <p>Additional provider results exist beyond this page.</p>}
      {result.receipt && <Facts data={{
        'Catalogue receipt':result.receipt.receipt,
        'Source':result.receipt.source==='approved-catalogue'?'Approved catalogue':'Registered adapter',
        'Observed at':result.receipt.observedAtUtc,
        'Catalogue expires at':result.receipt.expiresAtUtc
      }}/>}
    </>}
  </section>;
}
