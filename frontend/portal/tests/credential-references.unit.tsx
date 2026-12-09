import {cleanup,fireEvent,render,screen} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {DataScope,createScope} from '../src/session';
import {CredentialReferences,credentialSelection,referenceList,validationReceipt} from '../src/pages/credential-references';
import {installationGrants} from '../src/pages/installation';

const actor='20000000-0000-0000-0000-000000000011',version='20000000-0000-0000-0000-000000000012';
const operation='20000000-0000-0000-0000-000000000013';
const entry={ref:'a'.repeat(64),provider:'fixture',mechanism:'gateway-bearer',purposes:['gateway-inference'],
  recipient:'b'.repeat(64),version,state:'enrolled',upstreamValidity:'unknown',expiresAtUtc:null,qualifiedAtUtc:null,
  routeQualifiedAtUtc:'2026-12-09T10:00:00Z',routeExpiresAtUtc:'2026-12-09T10:10:00Z',receipt:'c'.repeat(64),owner:'deployment'};
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{ref:0},{ref:'A'.repeat(64)},{recipient:'name'},{receipt:'digest'},{version:'x'},{provider:1},{provider:'/private'},
  {owner:'tenant'},{state:'valid'},{upstreamValidity:'verified'},{expiresAtUtc:'now'},{qualifiedAtUtc:'now'},
  {routeQualifiedAtUtc:false},{routeQualifiedAtUtc:'soon'},{routeQualifiedAtUtc:'2026-88-99T08:00:00Z'},
  {routeExpiresAtUtc:'2026-12-09T10:00:00Z'},{routeExpiresAtUtc:0},{mechanism:'bearer'},{purposes:null},
  {purposes:[]},{purposes:['authorize-native-inference']}])('rejects inconsistent public custody fields %#',change=>
  expect(()=>credentialSelection({...entry,...change})).toThrow());
it('allows only declared instrument and gateway purposes and projects fields without private material',()=>{
  expect(credentialSelection({...entry,privateEnvelope:'excluded'})).not.toHaveProperty('privateEnvelope');
  expect(credentialSelection({...entry,mechanism:'instrument-issuer-bearer',purposes:['settle-native-inference','authorize-native-inference']}).purposes)
    .toEqual(['authorize-native-inference','settle-native-inference']);
  expect(referenceList({references:[]})).toEqual([]);
  for(const references of [[entry,entry],[entry,{...entry,ref:'d'.repeat(64)}],Array(17).fill(entry)])expect(()=>referenceList({references})).toThrow();
});
it('binds metadata validation to all three exact public identities and its current operation',()=>{
  const ok={operation,ref:entry.ref,version,receipt:entry.receipt,state:'selection-validated'};
  const item=credentialSelection(entry);
  expect(validationReceipt(ok,operation,item)).toBe(true);
  for(const change of [{operation:actor},{ref:'x'},{version:actor},{receipt:'x'},{state:'rotated'}])expect(()=>validationReceipt({...ok,...change},operation,item)).toThrow();
});
it('requires independently granted provider, credential read and validation at one current revision',()=>{
  const [provider,read,validate]=['installation.providers.read','installation.credentials.read','installation.credentials.validate'] as const;
  const grants=(operations:readonly string[],different='')=>installationGrants({principal:actor,identityKind:'user',authorizationVersion:1,workspace:null,
    installationGrants:operations.map(operation=>({operation,scope:'installation',revision:(operation===different?'b':'a').repeat(64)}))},actor);
  expect([...grants([validate,read])]).toEqual([]);expect(grants([provider,validate]).has(validate)).toBe(false);
  expect(grants([read,provider,validate],read).has(read)).toBe(false);expect(grants([read,provider,validate],validate).has(validate)).toBe(false);
  expect(grants([provider,read,validate])).toEqual(new Set([provider,read,validate]));
});
function display(validate:boolean,changed=false){
  let available=true;
  const writes:Record<string,unknown>[]=[];
  vi.spyOn(globalThis,'fetch').mockImplementation(async(input,init)=>{
    const path=new URL(String(input)).pathname;
    if(!available)return new Response('{}',{status:403});
    let result:unknown={references:[entry]};
    if(path.endsWith('/'+entry.ref))result=changed?{...entry,version:actor}:entry;
    if(path.endsWith('/operations')){
      const body=JSON.parse(String(init?.body));writes.push(body);
      result={operation:body.operation,...entry,state:'selection-validated'};
    }
    return new Response(JSON.stringify(result),{status:200});
  });
  const {scope}=createScope('fixture','',()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><CredentialReferences validate={validate}/></DataScope>);
  return {writes,withdraw:()=>{available=false;}};
}
it('loads public metadata explicitly and only validates after separate consent, then clears on authority loss',async()=>{
  const fixture=display(true);
  fireEvent.change(await screen.findByLabelText('Enrolled provider'),{target:{value:entry.ref}});
  await screen.findByText(/Upstream credential validity/);
  expect(fixture.writes).toEqual([]);
  fireEvent.click(screen.getByRole('button',{name:'Validate selected credential metadata'}));await screen.findByText('Selected public version and receipt verified.');
  expect(fixture.writes).toEqual([{operation:expect.stringMatching(/^[a-f0-9-]{36}$/),expectedVersion:version,expectedReceipt:entry.receipt,action:'validate-selection'}]);
  fixture.withdraw();fireEvent.click(screen.getByRole('button',{name:'Refresh credential references'}));
  await screen.findByRole('alert');expect(screen.queryByText(entry.receipt)).toBeNull();
});
it('supports detail-only readers and withholds changed selected metadata',async()=>{
  display(false);fireEvent.change(await screen.findByLabelText('Enrolled provider'),{target:{value:entry.ref}});
  await screen.findByText(/Upstream credential validity/);expect(screen.queryByRole('button',{name:'Validate selected credential metadata'})).toBeNull();
  cleanup();vi.restoreAllMocks();
  display(true,true);fireEvent.change(await screen.findByLabelText('Enrolled provider'),{target:{value:entry.ref}});
  await screen.findByRole('alert');expect(screen.queryByText(entry.receipt)).toBeNull();
});
it('identifies an empty enrolled inventory',async()=>{
  vi.spyOn(globalThis,'fetch').mockResolvedValue(new Response(JSON.stringify({references:[]})));
  const {scope}=createScope('fixture','',()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><CredentialReferences validate={false}/></DataScope>);
  await screen.findByText('No public provider credential references are enrolled.');
});
