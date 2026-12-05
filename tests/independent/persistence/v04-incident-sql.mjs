// Exercise production SQL literals with the adapter's parameter types and the migrated runtime role.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

export async function checkIncidentSql(db) {
    const source = readFileSync('src/Orchestrix.Persistence.PostgreSql/PostgreSqlOperationalIncidents.cs', 'utf8');
    const sql = [...source.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(m => m[1].trim());
    const definitions = [
        ['put_policy', 'uuid,uuid,bigint,uuid,jsonb', 'INSERT INTO observability.incident_policies'],
        ['current_policies', 'uuid', 'SELECT DISTINCT ON (rule_id)'],
        ['page_rules', 'uuid,uuid', 'SELECT DISTINCT ON (workspace_id,rule_id)'],
        ['policy_versions', 'uuid,uuid,bigint', 'SELECT actor_id, recorded_at, policy::text'],
        ['snapshot', 'uuid,uuid,bigint,bigint,timestamptz,timestamptz,text,smallint,numeric,bigint,text', 'INSERT INTO observability.incidents'],
        ['transition', 'uuid,uuid,bigint,bigint,timestamptz,text,smallint,uuid', 'INSERT INTO observability.incident_transitions'],
        ['exhaust_delivery', '', "UPDATE observability.incident_transitions SET delivery_status='Exhausted'"],
        ['claim_notification', '', 'WITH due AS'],
        ['settle_notification', 'uuid,uuid,bigint,smallint,text', 'UPDATE observability.incident_transitions SET delivery_status=$5'],
        ['read_history', 'uuid,uuid', 'SELECT revision,policy_version,recorded_at'],
        ['prune_notifications', 'timestamptz', 'DELETE FROM observability.incident_transitions'],
    ];
    for (const [name, types, prefix] of definitions) {
        const matches = sql.filter(statement => statement.startsWith(prefix));
        assert.equal(matches.length, 1, prefix);
        await db.exec('PREPARE v04i_' + name + (types ? '(' + types + ')' : '') + ' AS ' + matches[0]);
    }
    const uid = "'e641b34c-17bc-4701-a995-b67ea893affa'";
    const rule = "'17bfdf0b-879d-482c-9faa-496f7c1fed57'";
    const actor = "'bb6c11d1-2be3-439b-bc1e-ac8d2dcab306'";
    const scope = uid + ',' + rule;
    const call = async (op,args) => (await db.exec('EXECUTE v04i_'+op+(args ? '('+args+')' : '')))[0];
    const policy = await call('put_policy',scope+',1,'+actor+',\'{"rule":"test"}\'');
    assert.equal(policy.affectedRows,1);
    assert.equal((await call('current_policies',uid)).rows.length,1);
    assert.equal((await call('current_policies',actor)).rows.length,0);
    assert.equal((await call('page_rules','NULL,NULL')).rows.length,1);
    assert.equal((await call('policy_versions',scope+',0')).rows.length,1);
    await db.exec('BEGIN');
    await call('snapshot',scope+",1,1,now(),now(),'Open',2,12,5,'NormalVariation'");
    await call('transition',scope+",1,1,now(),'Opened',2,NULL");
    await db.exec('ROLLBACK');
    assert.equal((await call('read_history',scope)).rows.length,0);
    await call('snapshot',scope+",1,1,now(),now(),'Open',2,12,5,'NormalVariation'");
    await call('transition',scope+",1,1,now(),'Opened',2,NULL");
    const first=await call('claim_notification');
    assert.equal(first.rows[0].delivery_attempts,1);
    assert.equal((await call('claim_notification')).rows.length,0);
    assert.equal((await call('settle_notification',scope+",1,1,'Retry'")).affectedRows,1);
    const failed=(await call('read_history',scope)).rows[0];
    assert.equal(failed.delivery_status,'Retry');
    assert.equal(failed.delivered_at,null);
    await db.query("UPDATE observability.incident_transitions SET next_delivery_at=clock_timestamp()-interval '1 second' WHERE workspace_id=$1 AND rule_id=$2",
        [uid.slice(1,-1),rule.slice(1,-1)]);
    assert.equal((await call('claim_notification')).rows[0].delivery_attempts,2);
    assert.equal((await call('settle_notification',scope+",1,1,'Delivered'")).affectedRows,0);
    assert.equal((await call('settle_notification',scope+",1,2,'Delivered'")).affectedRows,1);
    assert.equal((await call('read_history',scope)).rows[0].delivery_status,'Delivered');
    assert.equal((await call('prune_notifications',"'2000-01-01Z'")).affectedRows,0);
    assert.equal((await call('prune_notifications',"'2100-01-01Z'")).affectedRows,1);
    console.log('PASS incident SQL policy scope/version, transactional rollback, deduplicated claim, delivery retry, stale acknowledgement, expiry');
}
