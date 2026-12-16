import { describe, expect, it } from 'vitest';
import { buildReview } from '../src/pages/engineering-intent';
import { reviewed, type Selection } from '../src/pages/engineering-review';

const id = (suffix: number) => '10000000-0000-0000-0000-' + String(suffix).padStart(12, '0');
const workspace = id(1);
const task = id(2);
const run = id(3);
const repository = id(4);
const sourceDigest = '1'.repeat(64);
const diffDigest = '2'.repeat(64);
const reportDigest = '3'.repeat(64);
const commit = '5'.repeat(40);
const candidate = 't04-candidate:' + '6'.repeat(64);
const revision = 'frozen-v1';

function binding() {
  return {
    selection: { workspace, task, run, revision, remote: {
      repository, digest: sourceDigest, diffDigest, reportDigest,
    } } satisfies Selection,
    changes: {
      evidence: { run, taskRevision: revision, diffDigest, baseRevisions: { [repository]: sourceDigest } },
      reportDigest,
      remoteSource: { repository, sourceDigest, repositoryId: 'managed-repo', repositoryKey: 'fixture', commit,
        candidateReference: candidate },
    },
    publication: {
      digest: '4'.repeat(64),
      manifest: { workspace, task, run, taskRevision: revision, diffDigest, reportDigest, acceptedEvidence: candidate,
        git: { repositoryId: 'managed-repo', repositoryKey: 'fixture', baseCommit: commit },
      },
    },
  };
}

type Binding = ReturnType<typeof binding>;

describe('canonical protected candidate review binding', () => {
  it('accepts exact remote and legacy local authority with their respective base evidence', () => {
    const { selection, changes, publication } = binding();
    expect(reviewed(changes, publication, selection)).toBe(true);
    expect(reviewed(changes, publication, { workspace, task, run, revision })).toBe(true);

    const local = { evidence: changes.evidence, reportDigest: changes.reportDigest };
    const localSelection = { workspace, task, run, revision };
    expect(reviewed({ ...local, evidence: { ...local.evidence, baseRevisions: { fixture: commit } } },
      publication, localSelection)).toBe(true);
    expect(reviewed(local, publication, localSelection)).toBe(false);
    expect(reviewed(local, publication, selection)).toBe(false);
  });

  const substitutions: Array<[string, (value: Binding) => void]> = [
    ['manifest seal', value => { value.publication.digest = 'invalid seal'; }],
    ['workspace', value => { value.publication.manifest.workspace = id(5); }],
    ['task', value => { value.publication.manifest.task = id(5); }],
    ['review run', value => { value.changes.evidence.run = id(5); }],
    ['empty selected revision', value => { value.selection.revision = ''; }],
    ['manifest revision', value => { value.publication.manifest.taskRevision = 'new revision'; }],
    ['diff digest', value => { value.changes.evidence.diffDigest = '7'.repeat(64); }],
    ['report digest', value => { value.changes.reportDigest = '7'.repeat(64); }],
    ['unrecognized repository selector', value => { value.changes.remoteSource.repository = 'unscoped'; }],
    ['extra source baseline', value => { value.changes.evidence.baseRevisions[id(5)] = '7'.repeat(64); }],
    ['incorrect base source digest', value => { value.changes.evidence.baseRevisions[repository] = '7'.repeat(64); }],
    ['repository alias', value => { value.changes.remoteSource.repositoryKey = 'foreign'; }],
    ['repository identifier', value => { value.changes.remoteSource.repositoryId = 'foreign'; }],
    ['noncanonical source commit', value => { value.changes.remoteSource.commit = 'wrong'; }],
    ['different valid source commit', value => { value.changes.remoteSource.commit = '7'.repeat(40); }],
    ['missing prior candidate reference', value => { value.changes.remoteSource.candidateReference = ''; }],
    ['different prior candidate reference', value => { value.changes.remoteSource.candidateReference = 'other'; }],
    ['stale selected repository', value => { value.selection.remote.repository = id(5); }],
    ['stale selected source digest', value => { value.selection.remote.digest = '7'.repeat(64); }],
    ['stale selected diff', value => { value.selection.remote.diffDigest = '7'.repeat(64); }],
    ['stale selected report', value => { value.selection.remote.reportDigest = '7'.repeat(64); }],
  ];

  it.each(substitutions)('refuses otherwise valid reviewed evidence with a substituted %s', (_name, substitute) => {
    const value = binding();
    substitute(value);
    expect(reviewed(value.changes, value.publication, value.selection)).toBe(false);
  });
});

it('displays visible directional escapes without changing the exact candidate binding', () => {
  const diffDigest = 'A'.repeat(64);
  const content = String.raw`before\u202Eafter`;
  const value = {
    evidence: { run, taskRevision: revision, baseRevisions: { [repository]: sourceDigest },
      diffDigest, changedFiles: ['example.txt'], checks: [{ name: 'review', exitCode: 0 }], outstandingRisks: [] },
    reportDigest,
    changes: [{ path: 'example.txt', before: null, after: { encoding: 'utf-8-escaped', content } }],
  };
  const intent = { run, taskRevision: revision };
  const source = { repository, digest: sourceDigest };
  expect(buildReview(value, intent, source)).toMatchObject({
    diffDigest, reportDigest, changes: [{ after: { encoding: 'utf-8-escaped', content } }],
  });
  expect(() => buildReview({ ...value, evidence: { ...value.evidence, run: id(9) } }, intent, source)).toThrow();
});
