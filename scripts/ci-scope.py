"""Compute PR impact from the exact merge parents, including removed paths."""
import json
import os
import re
import subprocess


SENSITIVE = re.compile(
    r"account|fund|meter|budget|bill|credit|settle|payment|cost|price|charg|ledger|"
    r"recover|restor|retry|legacy|rebind|inflight|backup|replay|renew|migrat|persist|"
    r"authority|security|credential|identity|auth|crypto|permission|privilege|policy|"
    r"platform|portable|linux|macos|darwin|windows|native|install|package|distrib|"
    r"bootstrap|deploy|upgrade|runtime|docker|publish|subscription|dispatch|scheduler",
    re.IGNORECASE)


def scope(event, target, paths):
    if event in ('schedule', 'workflow_dispatch'):
        return 'full'
    if event != 'pull_request' or target not in ('main', 'dev'):
        raise ValueError('Unexpected verification event')
    if not paths:
        return 'full'
    level = target
    for path in paths:
        path = path.lower()
        if path.endswith('.md') and (path.startswith('docs/') or path in ('readme.md', 'changelog.md')):
            continue
        if SENSITIVE.search(path):
            return 'full'
        if path.startswith('frontend/portal/') and path.endswith(('.css', '.tsx', '.ts', '.js', '.html')):
            level = 'portal' if level == 'dev' else level
        elif path.startswith(('src/confluxor.core/', 'src/confluxor.api/', 'tools/confluxorcli/')) and path.endswith('.cs'):
            level = 'main'
        else:
            # Includes workflows, verification tools, tests, build inputs and unknown paths.
            return 'full'
    return level


def matrix(level, event):
    if level == 'full':
        # Recovery, remote delivery and installed runtime have only release cases.
        return [i for i in range(16) if event != 'pull_request' or i not in (4, 6, 15)]
    # Always cover real PostgreSQL authority, schema, funding and access on dev.
    base = [9, 11, 12, 14]
    if level == 'dev':
        return base
    if level == 'portal':
        return sorted(base + [0, 7, 8, 10])
    if level == 'main':
        return sorted(base + [0, 1, 7, 8, 10])
    raise ValueError('Unknown verification level')


def git(*args):
    return subprocess.check_output(['git', *args])


def main():
    event = os.environ['GITHUB_EVENT_NAME']
    paths = []
    if event == 'pull_request':
        with open(os.environ['GITHUB_EVENT_PATH']) as stream:
            pr = json.load(stream)['pull_request']
        parents = git('show', '-s', '--format=%P', 'HEAD').decode().split()
        if parents != [pr['base']['sha'], pr['head']['sha']]:
            raise ValueError('Unexpected test merge parents')
        paths = git('diff', '--name-only', '--no-renames', '-z', parents[0], 'HEAD').decode().split('\0')[:-1]
    level = scope(event, os.environ.get('GITHUB_BASE_REF'), paths)
    # Include sensitive edits inside generically named code files.
    code = [p for p in paths if not p.lower().endswith('.md')]
    if level != 'full' and code:
        diff = git('diff', '--no-ext-diff', '--no-textconv', '--no-renames', '-U0',
                   parents[0], 'HEAD', '--', *(':(literal)' + path for path in code))
        if any(line.startswith(('Binary files ', 'new file mode 120', 'new file mode 160'))
               or (line.startswith(('+', '-')) and SENSITIVE.search(line))
               for line in diff.decode().splitlines()):
            level = 'full'
    print('Verification scope', level, 'Linux groups', matrix(level, event))
    with open(os.environ['GITHUB_OUTPUT'], 'a') as output:
        print('level=' + level, file=output)
        print('shards=' + json.dumps(matrix(level, event)), file=output)


if __name__ == '__main__':
    main()
