import { ApiError, record, rows } from '../api';
import { useAction } from '../session';
import { Feedback, Table } from '../ui';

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
export function ProviderModels({provider}:{provider:string}) {
  const action=useAction<ReturnType<typeof modelPage>>(false);
  if(!providerId.test(provider))return null;
  function discover(){
    void action.run(request=>request('/api/v1/platform/providers/'+encodeURIComponent(provider)+'/models',
      raw=>modelPage(raw,provider),{method:'POST'}));
  }
  return <section aria-label={'Model catalog for '+provider}>
    <button type="button" disabled={action.busy} onClick={discover}>Discover models for {provider}</button>
    <Feedback error={action.error} pending={action.busy}/>
    {action.result && <>
      {action.result.models.length ? <Table caption={'Discovered models for '+provider} data={action.result.models}
        columns={[{key:'id',title:'Catalog ID'},{key:'model',title:'Model'}]}/> : <p>The provider returned no visible models.</p>}
      {action.result.hasMore && <p>Additional provider results exist beyond this page.</p>}
    </>}
  </section>;
}
