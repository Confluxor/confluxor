import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { auditEvidence,foundationalRules } from '../src/pages/installation-governance';
import { InstallationAdministration, useInstallation } from '../src/pages/installation';

const request='10000000-0000-0000-0000-000000000001';
const decision={request,rule:'DeploymentControls',outcome:'Allowed',observedAtUtc:'2026-12-09T11:05:12.1234567+00:00',policyDigest:'a'.repeat(64),artifactDigest:null};
const page={decisions:[decision],hasMore:false,source:'retained-operational-events'};
const json=(data:unknown,status=200) => new Response(JSON.stringify(data),{status});
afterEach(() => {cleanup();vi.restoreAllMocks();});
it.each([{source:'unknown'},{decisions:null},{hasMore:true},{hasMore:0},{decisions:Array(101).fill(decision)}])('rejects unsupported audit envelope %#',change=>{
  expect(() => auditEvidence({...page,...change})).toThrow();
});
it.each([{request:'bad'},{rule:12},{outcome:'untrusted prose'},{observedAtUtc:null},{observedAtUtc:'tomorrow'},{observedAtUtc:'2026-90-91T99:00:00Z'},
  {artifactDigest:'unsuitable'},{policyDigest:undefined}])('rejects malformed evidence %#',change=>{
  expect(() => auditEvidence({...page,decisions:[{...decision,...change}]})).toThrow();
});
it('retains distinct decisions with the same request and excludes private projection fields',()=>{
  const outcome={...decision,outcome:'Denied',policyDigest:null,artifactDigest:'b'.repeat(64)};
  expect(auditEvidence({...page,decisions:[decision,{...outcome,actor:'private',workspace:'private',task:'private'}]})).toEqual({entries:[decision,outcome],hasMore:false});
});
const ids='tenant-isolation credential-isolation financial-integrity containment test-integrity publication-authorization audit-integrity privileged-exception-integrity'.split(' ');
const rules={policyVersion:1,rules:ids.map(rule=>({rule,version:1,exceptionEligible:false,consequence:'Protect '+rule}))};
function fixture(response:()=>Response, op='installation.governance.read',ruleResponse=()=>json({},404)) {
  const user={canReadIdentity:true,principal:request,secret:'audit-fixture',life:new AbortController()};
  const calls:string[]=[];
  vi.spyOn(globalThis,'fetch').mockImplementation(async input=>{
    const path=new URL(String(input)).pathname; calls.push(path);
    if(path.endsWith('/capabilities')) return json({principal:request,identityKind:'user',authorizationVersion:1,workspace:null,
      installationGrants:[{operation:op,revision:decision.policyDigest,scope:'installation'}]});
    if(path.endsWith('/governance/rules'))return ruleResponse();
    return response();
  });
  function Page(){const access=useInstallation(user);return access?<InstallationAdministration access={access}/>:null;}
  render(<Page/>);return calls;
}
it('renders bounded retention and clears earlier content when a refresh is empty or unavailable',async()=>{
  let reply=()=>json({...page,decisions:Array(100).fill(decision),hasMore:true});
  fixture(()=>reply());await screen.findByText('Earlier retained decisions exist beyond the latest 100.');
  reply=()=>json({...page,decisions:[]});fireEvent.click(screen.getByRole('button',{name:'Refresh decisions'}));
  await screen.findByText('No retained installation decisions were returned.');expect(screen.queryByRole('table')).toBeNull();
  reply=()=>json({},503);fireEvent.click(screen.getByRole('button',{name:'Refresh decisions'}));await screen.findByRole('alert');
  expect(screen.queryByText('No retained installation decisions were returned.')).toBeNull();
});
it.each([401,403,404])('removes concealed decisions after a refresh returning %i',async denial=>{
  let status=200;fixture(()=>json(page,status));await screen.findByText('DeploymentControls');
  status=denial;fireEvent.click(screen.getByRole('button',{name:'Refresh decisions'}));await waitFor(()=>expect(screen.queryByText('DeploymentControls')).toBeNull());
});
it('ordinary installation observation authority does not select audit',async()=>{
  const calls=fixture(()=>json({},503),'installation.observability.read');await screen.findByRole('alert');
  expect(calls.some(path=>path.endsWith('/governance'))).toBe(false);
});

it.each([{policyVersion:2},{rules:[]},{rules:[...rules.rules.slice(1),rules.rules[1]]},
  ...[{rule:2},{rule:'invented'},{version:2},{exceptionEligible:true},{consequence:null},{consequence:'  '},{consequence:'x'.repeat(513)}]
    .map(change=>({rules:[{...rules.rules[0],...change},...rules.rules.slice(1)]}))])('refuses inconsistent foundational policy %#',change=>{
  expect(()=>foundationalRules({...rules,...change})).toThrow();
});
it('renders all eight current consequences and clears foundational rules on denied refresh',async()=>{
  let status=200;
  fixture(()=>json(page),'installation.governance.read',()=>json(rules,status));
  const table=await screen.findByRole('table',{name:'Foundational safeguards and consequences'});
  for(const item of rules.rules)expect(table.textContent).toContain(item.consequence);
  status=403;fireEvent.click(screen.getByRole('button',{name:'Refresh safeguards'}));
  await waitFor(()=>expect(screen.queryByRole('table',{name:'Foundational safeguards and consequences'})).toBeNull());
});
