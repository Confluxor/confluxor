// Compare the production projection against the two authoritative PostgreSQL journal shapes.
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {pathToFileURL} from 'node:url';

const {PGlite} = await import(pathToFileURL(process.argv[2]));
const source = readFileSync(new URL('../../../src/Confluxor.Persistence.PostgreSql/PostgreSqlGuardrailHistory.cs', import.meta.url), 'utf8');
const sql = source.match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const db = new PGlite();
const id = n => '10000000-0000-0000-0000-' + String(n).padStart(12, '0');
const [workspace, actor, grant, preview, activation, used, denied, otherWorkspace, otherActor] = Array.from({length: 9}, (_, i) => id(i + 1));
const binding = 'a'.repeat(64);
const stamp = seconds => new Date(Date.UTC(2026, 11, 10, 12, 0, seconds));
const expiry = stamp(30);
const root = '00000000-0000-0000-0000-000000000000';

try {
  await db.exec(`CREATE SCHEMA observability;
    CREATE TABLE observability.guardrail_exception_events(workspace_id uuid,actor_id uuid,grant_id uuid,request_id uuid,
      rule_id text,operation_id text,policy_version integer,kind smallint,binding text,recorded_at timestamptz,expires_at timestamptz);
    CREATE TABLE observability.operational_events(workspace_id uuid,sequence bigserial,kind text,state integer,governance jsonb,observed_at timestamptz)`);
  const record = (request, grantId, kind, at, scope = workspace, recipient = actor) =>
    db.query("INSERT INTO observability.guardrail_exception_events VALUES ($1,$2,$3,$4,'fixture','fixture',1,$5,$6,$7,$8)",
      [scope, recipient, grantId, request, kind, binding, stamp(at), expiry]);
  // The activated journal row reuses the preview's grant ID as its request ID.
  await record(preview, activation, 1, 1);
  await record(activation, grant, 2, 2);
  await record(used, grant, 3, 3);
  await record(denied, grant, 4, 4);
  await record(grant, grant, 5, 31);
  await record(id(90), grant, 3, 3, otherWorkspace);
  await record(id(91), grant, 3, 3, workspace, otherActor);
  await record(id(92), id(93), 4, 4);
  const history = (at, state, patch = {}, scope = root) => db.query(
    "INSERT INTO observability.operational_events(workspace_id,kind,state,governance,observed_at) VALUES ($1,'security-decision',$2,$3,$4)",
    [scope, state, JSON.stringify({request: used, actor, recipient: actor, workspace, version: 1, rule: 9,
      outcome: 5, policyDigest: binding, before: 3, ...patch}), stamp(at)]);
  await history(3, 17, {outcome: 4});
  await history(4, 16, {outcome: 2, request: denied, before: 6});
  await history(38, 99);
  await history(39, 99, {workspace: otherWorkspace});
  await history(39, 99, {recipient: otherActor});
  await history(39, 99, {actor: otherActor});
  await history(39, 99, {privilegedEffect: {secret: 'sentinel'}});
  await history(39, 99, {policyDigest: 'b'.repeat(64)});
  await history(39, 99, {deployment: otherWorkspace}, otherWorkspace);
  await history(39, 99, {request: id(92)});

  const read = async (limit = 25, cursor = {}, selected = workspace, selectedActor = actor, selectedGrant = grant) => (
    await db.query(sql, [selected, selectedActor, selectedGrant, cursor.recorded_at ?? new Date(0), cursor.source ?? 0,
      cursor.request_id ?? root, cursor.ordinal ?? 0, limit, selected, '9', 99])).rows;
  const expected = [
    [preview, 'Preview', 'Allowed'], [activation, 'Activate', 'Allowed'], [used, 'Use', 'Exceptional'],
    [used, 'Use', 'Unconfirmed'], [denied, 'Request', 'Denied'], [denied, 'Request', 'Denied'],
    [grant, 'Restore', 'Expired'], [used, 'Reconcile', 'Reconciled'],
  ];
  const all = await read();
  assert.deepEqual(all.map(row => [row.request_id, row.action, row.outcome]), expected);
  assert.deepEqual(Object.keys(all[0]).sort(), ['action','expires_at','ordinal','outcome','recorded_at','request_id','source']);
  console.log('PASS ordered, redacted allowed, exceptional, denied, expired and reconciled journal records');
  const first = await read(5);
  assert.deepEqual(first.concat(await read(5, first.at(-1))), all);
  console.log('PASS exclusive pagination across tied lifecycle and mandatory security decisions');
  assert.deepEqual(await read(25, {}, otherWorkspace), []);
  assert.deepEqual(await read(25, {}, workspace, otherActor), []);
  assert.deepEqual(await read(25, {}, workspace, actor, id(93)), []);
  console.log('PASS wrong workspace, owner, recipient, binding, grant and privileged attribution exclusion');
} finally { await db.close(); }
