import {cleanup,fireEvent,render,screen,waitFor} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {InstallationInfrastructure,infrastructure} from '../src/pages/installation-infrastructure';
import {createScope,DataScope} from '../src/session';

const execution={state:'configured',mechanism:'declarative',parallelAuthor:true,workerSlots:3,source:'deployment',topology:'worker',containment:'declarative-checks',
  requiredHostOs:null,guestOs:null,hostLocation:null,memoryLimitBytes:null};
const observed={operatingSystem:'macos',processArchitecture:'Arm64',osArchitecture:'Arm64',logicalProcessors:4,process64Bit:true,observedAtUtc:'2026-12-09T11:12:13Z'};
const readiness={state:'unverified',maintenanceEvidence:null};
const page={version:1,revision:'b'.repeat(64),owner:'deployment',observed,execution,readiness};
const off={...execution,state:'unconfigured',mechanism:null,source:'none',topology:'management-only',containment:null,workerSlots:0,parallelAuthor:false};
const guest={...execution,mechanism:'windows-isolated',topology:'worker-and-hyperv-guest',containment:'isolated-guest-check',requiredHostOs:'windows',guestOs:'linux',source:'approved-generation'};
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{version:2},{revision:'bad'},{revision:'A'.repeat(64)},{owner:'self'},{readiness:{...readiness,state:'verified'}},{readiness:{...readiness,maintenanceEvidence:'made up'}},
  ...[{state:'none'},{workerSlots:-1},{workerSlots:1.5},{workerSlots:33},{workerSlots:'3'},{parallelAuthor:null},{hostLocation:'private'},{memoryLimitBytes:4},
    {source:'none'},{mechanism:'arbitrary'},{workerSlots:0},{topology:'other'},{containment:null},{guestOs:'linux'},{requiredHostOs:'linux'}]
    .map(change=>({execution:{...execution,...change}})),
  ...[{mechanism:'declarative'},{source:'deployment'},{topology:'worker'},{containment:'claimed'},{workerSlots:1},{parallelAuthor:true}]
    .map(change=>({execution:{...off,...change}})),
  ...[{topology:'worker'},{containment:'declarative-checks'}].map(change=>({execution:{...guest,...change}})),
  ...[{operatingSystem:'named-host'},{operatingSystem:null},{processArchitecture:'unknown'},{osArchitecture:false},{logicalProcessors:0},{logicalProcessors:1.5},
    {logicalProcessors:'4'},{process64Bit:1},{observedAtUtc:null},{observedAtUtc:'private'},{observedAtUtc:'2026-99-00T12:33:40Z'}].map(change=>({observed:{...observed,...change}})),
])('rejects unsupported or inconsistent infrastructure declaration %#',change=>{expect(()=>infrastructure({...page,...change})).toThrow();});
it('preserves management-only, declarative and isolated topology without exposing private source fields',()=>{
  for(const selected of [execution,off,guest]){
    const result=infrastructure({...page,execution:{...selected,account:'private'},observed:{...observed,host:'private'},credentials:'private'});
    expect(result.execution.topology).toBe(selected.topology);expect(result.execution.source).toBe(selected.source);
    expect(JSON.stringify(result)).not.toContain('private');
  }
});
it('removes previously observed infrastructure when current scope cannot disclose it',async()=>{
  let status=200;
  vi.spyOn(globalThis,'fetch').mockImplementation(async input=>{
    expect(new URL(String(input)).pathname).toBe('/api/v1/platform/infrastructure');return new Response(JSON.stringify(page),{status});
  });
  const {scope}=createScope('fixture','',()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><InstallationInfrastructure/></DataScope>);
  await screen.findByText('declarative-checks');expect(screen.getByText(/Maintenance readiness is unverified/)).toBeTruthy();
  status=403;fireEvent.click(screen.getByRole('button',{name:'Refresh infrastructure'}));await waitFor(()=>expect(screen.queryByText('declarative-checks')).toBeNull());
});
