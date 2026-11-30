"""Run the actual updater helper against isolated self-contained installs."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def main(executable):
    executable = Path(executable).resolve()
    source = executable.parent
    shipped = json.loads((source / 'sidepulse-install.json').read_text(encoding='utf-8'))
    fixture = Path(__file__).resolve().parents[1] / 'tests/SidePulse.UpdateFixture/SidePulse.UpdateFixture.csproj'
    subprocess.run(['dotnet', 'build', str(fixture), '-c', 'Release', '--nologo'], check=True)
    with tempfile.TemporaryDirectory(prefix='SidePulse updater ü ') as temporary:
        root = Path(temporary).resolve()
        env = dict(os.environ, SIDEPULSE_NET_HOME=str(root / 'state'))
        for scenario in ('success', 'rollback', 'changed-user-files'):
            fail = scenario == 'rollback'
            changed = scenario == 'changed-user-files'
            expected_failure = fail or changed
            home = root / scenario
            target = home / 'installation'
            job = home / '.sidepulse-update-smoke'
            stage = job / 'stage'
            helper = job / 'helper'
            # A deliberately incorrect expected version exercises real startup rollback.
            for destination in (target, stage):
                shutil.copytree(source, destination)
            (target / 'personal.txt').write_text('before', encoding='utf-8')
            expected = '99.0.0' if fail else shipped['Version']
            if fail:
                (stage / 'sidepulse-install.json').write_text(json.dumps(dict(shipped, Version=expected)), encoding='utf-8')
            initial = subprocess.run([str(target / executable.name), 'update', 'status', '--json'], env=env, capture_output=True, text=True, timeout=15)
            assert initial.returncode == 0, (initial.stdout, initial.stderr)
            receipt = Path(json.loads(initial.stdout)['receipt'])
            subprocess.run(['dotnet', 'run', '--no-build', '-c', 'Release', '--project', str(fixture), '--',
                            str(target), str(stage), str(job), expected, shipped['Runtime']], env=env, check=True, timeout=45)
            plan_path = job / 'plan.json'
            plan = json.loads(plan_path.read_text(encoding='utf-8'))
            backup = Path(plan['Backup'])
            if changed:
                (target / 'personal.txt').write_text('edited after preparation', encoding='utf-8')
            result = subprocess.run([str(helper / executable.name), 'internal-update', '--plan', str(plan_path)],
                                    env=env, capture_output=True, text=True, timeout=75, cwd=job)
            assert result.returncode == (1 if expected_failure else 0), (result.returncode, result.stdout, result.stderr, receipt.read_text(encoding='utf-8') if receipt.exists() else 'no receipt')
            state = json.loads(receipt.read_text(encoding='utf-8'))
            assert state['State'] == ('failed' if expected_failure else 'installed'), state
            current = json.loads((target / 'sidepulse-install.json').read_text(encoding='utf-8'))
            assert current['Version'] == shipped['Version']
            version = subprocess.run([str(target / executable.name), '--version'], env=env, capture_output=True, text=True, timeout=15)
            assert version.returncode == 0 and version.stdout.strip() == shipped['Version']
            status = subprocess.run([str(target / executable.name), 'update', 'status', '--json'], env=env, capture_output=True, text=True, timeout=15)
            assert status.returncode == (1 if expected_failure else 0) and json.loads(status.stdout)['state'] == state['State']
            assert (target / 'personal.txt').read_text(encoding='utf-8') == ('edited after preparation' if changed else 'before')
            if changed:
                assert not backup.exists(), 'Conflict should refuse before exchanging directories'
            else:
                assert (job / 'failed-package').exists() if fail else backup.exists()
            print('Native updater ' + ('post-prepare user-file refusal' if changed else 'startup failure rollback' if fail else 'replacement and backup') + ' passed.', flush=True)


if __name__ == '__main__':
    main(sys.argv[1])
