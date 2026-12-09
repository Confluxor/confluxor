import {ApiError,digest,record} from '../api';
import {useRead} from '../session';
import {Facts,Feedback,Panel} from '../ui';

export const infrastructureGrant='installation.infrastructure.read';
const invalid=()=>new ApiError(0,'Installation infrastructure evidence could not be verified.');
const architectures=new Set(['X86','X64','Arm','Arm64','Wasm','S390x','LoongArch64','Armv6','Ppc64le','RiscV64']);
const architecture=(value:unknown):value is string=>typeof value==='string' && architectures.has(value);

export function infrastructure(raw:unknown) {
  const {version,revision,owner,execution,observed,readiness}=record(raw);
  const e=record(execution),o=record(observed),r=record(readiness);
  if(version!==1 || owner!=='deployment' || !digest(revision) || revision!==revision.toLowerCase() ||
     r.state!=='unverified' || r.maintenanceEvidence!==null || e.hostLocation!==null || e.memoryLimitBytes!==null)throw invalid();
  const {parallelAuthor,workerSlots,source,mechanism,topology,containment}=e;
  if(typeof parallelAuthor!=='boolean' || typeof workerSlots!=='number' || !Number.isInteger(workerSlots) || workerSlots<0 || workerSlots>32)throw invalid();
  if(e.state==='unconfigured'){
    if(mechanism!==null || source!=='none' || topology!=='management-only' || containment!==null || workerSlots!==0 || parallelAuthor)throw invalid();
  } else if(e.state==='configured'){
    if(!workerSlots || source!=='deployment' && source!=='approved-generation')throw invalid();
    if(mechanism==='declarative'){
      if(topology!=='worker' || containment!=='declarative-checks')throw invalid();
    } else if(mechanism!=='windows-isolated' || topology!=='worker-and-hyperv-guest' || containment!=='isolated-guest-check')throw invalid();
  } else throw invalid();
  const isolated=mechanism==='windows-isolated';
  if(e.requiredHostOs!==(isolated?'windows':null) || e.guestOs!==(isolated?'linux':null))throw invalid();
  const {operatingSystem,processArchitecture,osArchitecture,logicalProcessors,process64Bit,observedAtUtc}=o;
  if(typeof operatingSystem!=='string' || !['macos','linux','windows','other'].includes(operatingSystem) ||
    !architecture(processArchitecture) || !architecture(osArchitecture) || typeof logicalProcessors!=='number' ||
    !Number.isSafeInteger(logicalProcessors) || logicalProcessors<1 || typeof process64Bit!=='boolean' ||
    typeof observedAtUtc!=='string' || !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(observedAtUtc) ||
    !Number.isFinite(Date.parse(observedAtUtc)))throw invalid();
  return {revision,execution:{state:e.state,mechanism,source,topology,containment,parallelAuthor,workerSlots,requiredHostOs:e.requiredHostOs,guestOs:e.guestOs},
    observed:{operatingSystem,processArchitecture,osArchitecture,logicalProcessors,process64Bit,observedAtUtc}};
}
export function InstallationInfrastructure() {
  const view=useRead('/api/v1/platform/infrastructure',infrastructure);
  if(view.error instanceof ApiError && [401,403,404].includes(view.error.status))return null;
  return <Panel title="Installation infrastructure" actions={<button type="button" onClick={()=>void view.refetch()}>Refresh infrastructure</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <>
      <h3>Execution configuration</h3><Facts data={view.data.execution}/><p>Configuration revision <code>{view.data.revision}</code></p>
      <h3>Observed host</h3><Facts data={view.data.observed}/>
      <p>Maintenance readiness is unverified. Host location and executor memory limit are unavailable.</p>
    </>}
  </Panel>;
}
