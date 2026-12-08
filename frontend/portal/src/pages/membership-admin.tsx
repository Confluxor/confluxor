import { useState } from 'react';
import { id, object, query, record, rows, text, uuid, version, type Row } from '../api';
import { useAction, useRead, useWorkspace } from '../session';
import { Confirm, Facts, Feedback, Panel } from '../ui';
import { acknowledged, cursorBy, DetailsSections, keyColumns, Paged } from './data';
import { monetary, Usage } from './financial';

const role = (value: unknown) => value === 1 || value === 'Administrator' ? 'Administrator' : 'Engineer';
const state = (value: unknown) => ({ '0': 'Invited', '1': 'Active', '2': 'Disabled' })[String(value)] ?? text(value);
export function Members() {
  const base = useWorkspace();
  const [selected,setSelected] = useState<Row>();
  const [invite,setInvite] = useState('');
  const invitation = useAction<Row | null>();
  const history = useRead(selected ? base + '/membership-history' : null, rows);
  const memberHistory = history.error ? [] : (history.data ?? []).filter(entry => object(entry.membership)?.principal === selected?.principal);
  const member = memberHistory.map(entry => object(entry.membership)).sort((first, second) =>
    Number(second?.revision ?? 0) - Number(first?.revision ?? 0))[0] ?? selected;
  return <>
    <Paged path={base + '/members'} title="Workspace members" columns={[
      ...keyColumns('principal','revision'), { key: 'role', render: row => role(row.role) }, { key: 'status', render: row => state(row.status) },
    ]} cursor={cursorBy('principal')} action={row => <button type="button" onClick={() => setSelected(row)}>Manage member {text(row.principal).slice(0,8)}</button>}/>
    <Panel title="Invite a verified principal"><p>The identity must already be registered by the identity operator. New invitations start at revision zero.</p>
      <div className="filters"><label>Verified principal ID<input value={invite} onChange={event => setInvite(event.target.value)} maxLength={36}/></label>
        <Confirm label="Create invitation" disabled={invitation.busy || !uuid(invite)} action={() => {
          const target = id(invite);
          setInvite('');
          void invitation.run(request => request(base + '/members/' + target + '/invitation?revision=0', acknowledged, { method: 'PUT' }));
        }}><p>Invite <code>{invite}</code> as an engineer at initial revision zero.</p></Confirm>
      </div><Feedback error={invitation.error} pending={invitation.busy}/>{invitation.result !== undefined && <p role="status">Invitation recorded.</p>}
    </Panel>
    {member && uuid(member.principal) && <><MemberActions key={[member.principal,member.revision].join(':')} member={member}/>
      <Credit key={member.principal} member={member.principal}/><Usage member={member.principal}/>
      <Panel title="Membership history"><Feedback error={history.error} pending={history.isPending}/>{!history.error && history.data &&
        <DetailsSections data={{ entries: memberHistory }} keys={['entries']}/>}</Panel></>}
  </>;
}
function MemberActions({ member }: { member: Row }) {
  const base = useWorkspace();
  const action = useAction<Row|null>();
  const [attempted,setAttempted] = useState(false);
  const [next,setNext] = useState(role(member.role) === 'Administrator' ? 'Engineer' : 'Administrator');
  const principal = id(member.principal);
  function update(change: string, role?: string) {
    if (attempted || !version(member.revision)) return;
    setAttempted(true);
    void action.run(request => request(base + '/members/' + principal + '/' + change + query({ revision: Number(member.revision), role }), acknowledged, { method: 'PUT' }));
  }
  return <Panel title="Current member authority"><Facts data={{...member, role: role(member.role), status: state(member.status)}}/>
    <div className="actions">
      {state(member.status) === 'Active' && <><label>New role<select value={next} onChange={event => setNext(event.target.value)}><option>Engineer</option><option>Administrator</option></select></label>
        <Confirm label="Change role" disabled={attempted || next === role(member.role)} action={() => update('role',next)}><p>Change {role(member.role)} to {next} at member revision {String(member.revision)}.</p></Confirm></>}
      {state(member.status) === 'Disabled' ?
        <Confirm label="Reinvite member" disabled={attempted} action={() => update('invitation')}><p>Reinvite this principal at revision {String(member.revision)}.</p></Confirm> :
        <Confirm label="Disable membership" disabled={attempted} action={() => update('disabled')}><p>Withdraw workspace access at revision {String(member.revision)}.</p></Confirm>}
    </div><Feedback error={action.error} pending={action.busy}/>
    {action.result !== undefined && <p role="status">Membership change recorded. Refresh membership to see its new version.</p>}
  </Panel>;
}
function Credit({ member }: { member: string }) {
  const path = useWorkspace() + '/members/' + member;
  const balance = useRead(path + '/balance', record);
  const [change,setChange] = useState(1);
  const [reason,setReason] = useState('');
  const [usd,setUsd] = useState('');
  const [used,setUsed] = useState<number>();
  const result = useAction<Row>();
  const data = balance.error ? undefined : balance.data;
  const amount = usd.trim() ? monetary(usd.trim()) : null;
  const valid = (usd.trim() ? amount !== null : change === 3) && reason.trim().length > 0;
  const before = object(data?.balance);
  const operations = ['Enrol pilot credit','Top up','Revoke unused credit','Set hard ceiling'];
  return <Panel title="Versioned member credit" actions={<button type="button" onClick={() => void balance.refetch()}>Reload credit</button>}>
    <Feedback error={balance.error} pending={balance.isPending}/>{data && <Facts data={{ version: data.version ?? null, ...(before ?? { balance: null }) }}/>}
    <div className="stack narrow"><label>Credit operation<select value={change} onChange={event => setChange(Number(event.target.value))}>
      {operations.map((name,index) => <option key={name} value={index}>{name}</option>)}</select></label>
      <label>Amount in USD<input value={usd} onChange={event => setUsd(event.target.value)} inputMode="decimal" maxLength={20}/></label>
      {usd && amount === null && <p role="status">Use a non-negative amount representable exactly with up to six decimals.</p>}
      <label>Reason<textarea value={reason} onChange={event => setReason(event.target.value)} maxLength={512}/></label>
      <Confirm label="Apply versioned credit change" disabled={!valid || !version(data?.version) || used === data.version || result.busy} action={() => {
        if (!version(data?.version) || !valid) return;
        setUsed(data.version);
        void result.run(request => request(path + '/credit-adjustments', record, { method: 'POST', body: {
          operation: crypto.randomUUID(), version: data.version!, change, usd: amount, reason: reason.trim(),
        } }));
      }}><p>{operations[change]} · {amount === null ? 'No ceiling value' : amount + ' USD'} · Current version {String(data?.version ?? 'unavailable')}</p><p>{reason}</p></Confirm>
    </div><Feedback error={result.error} pending={result.busy}/>{result.result && <><h3>Credit before and after</h3><Facts data={result.result}/></>}
  </Panel>;
}
