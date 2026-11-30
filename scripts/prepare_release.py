"""Prepare or resume one immutable release draft; never publish or replace assets."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
from urllib.parse import quote

from verify_release import verify

NAMES = {f'spn-{platform}-{arch}' + ('.zip' if platform == 'win' else '.tar.gz')
         for platform in ('win', 'linux', 'osx') for arch in ('x64', 'arm64')} | {'SHA256SUMS'}
MARKER = 'spn-release-plan-v1:'


class GitHub:
    def __init__(self, repository):
        if not re.fullmatch(r'[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+', repository):
            raise ValueError('Invalid repository name')
        self.repository = repository

    def api(self, path, method='GET', payload=None, file=None):
        command = ['gh', 'api', path, '--method', method]
        data = None
        if payload is not None:
            command += ['--input', '-']
            data = json.dumps(payload)
        if file is not None:
            command += ['--input', str(file), '-H', 'Content-Type: application/octet-stream']
        response = subprocess.run(command, input=data, capture_output=True, text=True, check=True)
        return json.loads(response.stdout)

    def releases(self):
        releases = []
        page = 1
        while True:
            batch = self.api(f'repos/{self.repository}/releases?per_page=100&page={page}')
            releases.extend(batch)
            if len(batch) < 100:
                return releases
            page += 1

    def get(self, release_id):
        return self.api(f'repos/{self.repository}/releases/{release_id}')

    def create(self, payload):
        return self.api(f'repos/{self.repository}/releases', 'POST', payload=payload)

    def upload(self, release_id, path):
        return self.api(f'https://uploads.github.com/repos/{self.repository}/releases/{release_id}/assets?name={quote(path.name)}', 'POST', file=path)


def metadata(release, version, commit, notes):
    if not release.get('draft'):
        raise ValueError('Version is already published; choose a new version and matching release notes. No release was modified.')
    if (release['tag_name'] != 'v' + version or release['target_commitish'] != commit
            or release['name'] != 'SidePulse.NET ' + version or release['prerelease'] != ('-' in version)):
        raise ValueError('Existing draft metadata differs. Review it; no release was modified.')
    body = release.get('body') or ''
    pattern = r'\n\n<!-- ' + MARKER + r'([^\n]+) -->\n?'
    matches = list(re.finditer(pattern, body))
    if len(matches) != 1 or matches[0].end() != len(body) or body[:matches[0].start()] != notes.strip():
        raise ValueError('Existing draft notes or provenance differ. No release was modified.')
    plan = json.loads(matches[0][1])
    if (plan.get('commit') != commit or not re.fullmatch(r'[1-9][0-9]*', str(plan.get('run', '')))
            or set(plan.get('files', {})) != NAMES):
        raise ValueError('Existing draft provenance is invalid')
    for entry in plan['files'].values():
        if not isinstance(entry.get('size'), int) or entry['size'] <= 0 or not re.fullmatch(r'sha256:[0-9a-f]{64}', entry.get('digest', '')):
            raise ValueError('Invalid draft asset inventory')
    seen = set()
    for asset in release['assets']:
        name = asset['name']
        if name in seen or name not in plan['files'] or any(asset.get(key) != plan['files'][name][key] for key in ('size', 'digest')):
            raise ValueError('Existing draft assets differ from the verified inventory. Nothing will be overwritten.')
        seen.add(name)
    return plan, NAMES - seen


def inspect(api, version, commit, notes):
    matches = [r for r in api.releases() if r['tag_name'] == 'v' + version]
    if any(not r['draft'] for r in matches):
        raise ValueError('Version is already published; choose a new version and matching release notes. No release was modified.')
    if len(matches) > 1:
        raise ValueError('Multiple drafts exist for this version. Resolve the ambiguity before preparing another release.')
    if not matches:
        return None, None, NAMES
    release = api.get(matches[0]['id'])
    plan, missing = metadata(release, version, commit, notes)
    return release, plan, missing


def preflight(api, version, commit, notes, run):
    release, plan, missing = inspect(api, version, commit, notes)
    return {'mode': 'new' if release is None else 'resume' if missing else 'complete',
            'release_run': str(plan['run'] if plan else run)}


def prepare(api, root, version, commit, notes, run):
    # Refuse a published version before touching local artifacts or remote state.
    release, plan, missing = inspect(api, version, commit, notes)
    if release is not None and not missing:
        return release['id']
    verify(root, version)
    inventory = {name: {'size': (root / name).stat().st_size,
                        'digest': 'sha256:' + hashlib.sha256((root / name).read_bytes()).hexdigest()}
                 for name in sorted(NAMES)}
    if plan is not None and inventory != plan['files']:
        raise ValueError('Resume requires the original verified build artifacts. Existing assets were preserved.')
    if release is None:
        plan = {'commit': commit, 'run': str(run), 'files': inventory}
        body = notes.strip() + '\n\n<!-- ' + MARKER + json.dumps(plan, sort_keys=True, separators=(',', ':')) + ' -->\n'
        release = api.create({'tag_name': 'v' + version, 'target_commitish': commit, 'draft': True,
                              'prerelease': '-' in version, 'name': 'SidePulse.NET ' + version, 'body': body})
    # Check ID, draft state, metadata and digest inventory before each non-overwriting upload.
    # Never retry a POST after an ambiguous result; the next run reconciles server state.
    for name in sorted(NAMES):
        current, current_plan, current_missing = inspect(api, version, commit, notes)
        if current is None or current['id'] != release['id'] or current_plan != plan:
            raise ValueError('Release changed during preparation. Stop and review it.')
        if name in current_missing:
            api.upload(release['id'], root / name)
    final = api.get(release['id'])
    _, missing = metadata(final, version, commit, notes)
    if missing:
        raise ValueError('Draft is incomplete; rerun preparation to resume its original artifacts')
    return release['id']


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--preflight', action='store_true')
    parser.add_argument('--directory', type=Path)
    args = parser.parse_args()
    version, commit, run = (os.environ[name] for name in ('RELEASE_VERSION', 'RELEASE_COMMIT', 'RELEASE_RUN'))
    if not re.fullmatch(r'\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?', version):
        raise ValueError('Invalid release version')
    if not re.fullmatch(r'[0-9a-f]{40}', commit) or not re.fullmatch(r'[1-9][0-9]*', run):
        raise ValueError('A full commit SHA and originating workflow run ID are required')
    notes = Path('docs/releases', version + '.md').read_text(encoding='utf-8')
    api = GitHub(os.environ['GH_REPO'])
    if args.preflight:
        decision = preflight(api, version, commit, notes, run)
        if os.environ.get('GITHUB_OUTPUT'):
            with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as output:
                for key, value in decision.items():
                    output.write(f'{key}={value}\n')
        print(json.dumps(decision))
    else:
        if args.directory is None:
            parser.error('--directory is required to prepare a draft')
        print('Unpublished draft verified:', prepare(api, args.directory, version, commit, notes, run))


if __name__ == '__main__':
    main()
