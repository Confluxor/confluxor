import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFile} from 'node:fs/promises';

const fundingPrefix = [
    '8468de747c1f70acf0ca2622492aec11c2c1a7c13653462153cd23e132d82f11',
    'c87dde948741906c8b15342f411539f504e0a160989dff4357dd9c51e7a23d8d'
];
const digest = bytes => createHash('sha256').update(bytes).digest('hex');

// Pin the complete original 26-migration qualification input independently for each
// lineage. Additional installed stages must be contiguous and represented by the
// embedded portable catalog, whose entries carry their approval-time SHA-256.
export async function verifiedMigrationInventory(migrations, names, portable) {
    const catalog = await readFile(new URL('MigrationCatalog.cs', migrations), 'utf8');
    const sql = new URL('../../Orchestrix.Persistence.PostgreSql/Migrations/Sql/', migrations);
    const rows = [...catalog.matchAll(/^\s*\[(1\d{3})\]\s*=\s*\("([a-z0-9_]+)", "([a-f0-9]{64})"\)/gm)];
    assert(rows.length >= 26);
    assert.equal(names.length, rows.length);
    const prefix = [];
    for (const [i, [, id, stem, approved]] of rows.entries()) {
        assert.equal(Number(id), 1001 + i);
        const name = names[i];
        assert.equal(name, (portable ? 'portable.' + id : i + 1) + '__' + stem + '.sql');
        const hash = digest(await readFile(new URL(name, sql)));
        if (portable) assert.equal(hash, approved);
        if (i < 26) prefix.push(name + ' ' + hash + '\n');
    }
    assert.equal(digest(prefix.join('')), fundingPrefix[Number(portable)]);
    return true;
}

// SQL copied out of a C# raw interpolated string must resolve the production
// constants just as the compiled migration boundary does.
export function bindSchemaConstants(sql, source, limits) {
    sql = sql.replaceAll(/\{\{(SenderAuthority\w+|MeteredSenderAuthority\w+)\}\}/g, (_, name) => {
        const match = source.match(new RegExp('const string ' + name + ' = "([^"]+)";'));
        assert(match, 'Missing production portable boundary constant ' + name);
        return match[1];
    });
    const bytes = limits.match(/const int StoredInputBytes = ([0-9]+) \* ([0-9]+);/);
    assert(bytes, 'Missing production stored input bound');
    sql = sql.replaceAll('{{Confluxor.Core.PersonalBuildTechnicalBounds.StoredInputBytes}}', Number(bytes[1]) * Number(bytes[2]));
    assert(!sql.includes('{{'), 'Unresolved production portable boundary interpolation');
    return sql;
}
