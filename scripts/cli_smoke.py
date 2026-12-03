"""Exercise published CLI, local hooks and a simulated device without hardware."""
import json
import hashlib
import zipfile
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time


def firmware_checks(exe, environment):
    with tempfile.TemporaryDirectory(prefix='SidePulse firmware ü ') as directory:
        root = Path(directory)
        device = root / 'device'
        device.mkdir()
        (device / 'STATUS.TXT').write_text('app_version 1.1.16\nserial SPD-000123\n', encoding='utf-8')
        payload = bytes(range(256)) * 3
        files = {'FIRMWARE.BIN': payload,
                 'README.txt': b'SidePulse Dot firmware update - version 1.1.17\n',
                 'RELEASE_NOTES.txt': b'Smoke fixture\n'}
        files['SHA256SUMS.txt'] = '\n'.join(hashlib.sha256(data).hexdigest() + '  ' + name for name, data in files.items()).encode()
        package = root / 'sidepulse-dot-1.1.17-ota.zip'
        with zipfile.ZipFile(package, 'w') as archive:
            for name, data in files.items():
                archive.writestr(name, data)
        env = dict(environment, SIDEPULSE_NET_HOME=str(root / 'config'))
        def invoke(*args, success=True):
            response = subprocess.run([exe, *args, '--json'], env=env, capture_output=True, text=True, timeout=25)
            assert (response.returncode == 0) == success, (args, response.stdout, response.stderr)
            return json.loads(response.stdout if success else response.stderr)
        version = invoke('firmware', 'version', '--device', str(device))
        assert version[0]['Serial'] == 'SPD-000123'
        result = invoke('firmware', 'upgrade', '--device', str(device), '--file', str(package), '--dry-run')
        assert result[0]['State'] == 'verified' and result[0]['DryRun']
        assert not (device / 'FIRMWARE.BIN').exists() and not (root / 'config').exists()
        for option in ('--dryrun', '--dry-run=false', '--file='):
            invoke('firmware', 'upgrade', '--device', str(device), option, success=False)
            assert not (device / 'FIRMWARE.BIN').exists()
        invoke('storage', 'status', '--unknown', success=False)
        result = invoke('firmware', 'upgrade', '--device', str(device), '--file', str(package))
        assert result[0]['State'] == 'transferred-reconnect-to-confirm'
        assert (device / 'FIRMWARE.BIN').read_bytes() == payload
        (device / 'STATUS.TXT').write_text('app_version 1.1.18\nserial SPD-000123\n', encoding='utf-8')
        invoke('firmware', 'upgrade', '--device', str(device), '--file', str(package), success=False)
        assert (device / 'FIRMWARE.BIN').read_bytes() == payload


def main():
    exe = str(Path(sys.argv[1]).resolve())

    child_env = os.environ.copy()

    def run(*args, input=None):
        result = subprocess.run([exe, *args], input=input, text=True, capture_output=True, timeout=10, env=child_env)
        assert result.returncode == 0, (args, result.stdout, result.stderr)
        return result

    firmware_checks(exe, child_env)
    version = run('--version').stdout
    assert version and version == run('-v').stdout
    assert run('--version', '--quiet').stdout == ''
    assert version == run('--version', '--no-interactive').stdout
    preview = json.loads(run('state', 'working', '--dry-run', '--json').stdout)
    assert preview['program'] == 'off\n#00e5ff 1.6s pulse\nrepeat'
    malformed = run('hook', 'preToolUse', input='invalid')
    assert not malformed.stdout and not malformed.stderr
    disconnected = run('hook', 'agentStop', input=json.dumps({'sessionId': 'a', 'timestamp': 1, 'stopReason': 'end_turn'}))
    assert not disconnected.stdout and not disconnected.stderr
    with tempfile.TemporaryDirectory(prefix='SidePulse test ü ') as directory:
        child_env['SIDEPULSE_NET_HOME'] = str(Path(directory) / 'config')
        settings_path = Path(child_env['SIDEPULSE_NET_HOME']) / 'settings.json'
        assert json.loads(run('target', 'list', '--json').stdout) == []
        assert not settings_path.parent.exists(), 'Listing aliases created configuration'
        alias_device = Path(directory) / 'alias-device'
        alias_device.mkdir()
        (alias_device / 'LEDS.LED').write_text('off', encoding='utf-8')
        (alias_device / 'STATUS.TXT').write_text('app_version 1.1.17\nserial SPD-999987\n', encoding='utf-8')
        run('target', 'bind', 'desk', str(alias_device))
        assert json.loads(run('target', 'list', '--json').stdout) == [
            {'Alias': 'desk', 'Status': 'disconnected', 'Path': None}
        ]
        run('target', 'remove', 'desk')
        assert json.loads(run('target', 'list', '--json').stdout) == []
        initial = json.loads(run('settings', '--json').stdout)
        assert initial['preferences']['Brightness'] == 100 and not settings_path.exists()
        run('settings', 'set', '--brightness', '42', '--shell', 'bash', '--dry-run')
        assert not settings_path.exists(), 'Settings preview wrote configuration'
        run('settings', 'set', '--brightness', '42', '--shell', 'bash')
        persisted = json.loads(run('settings', 'show', '--json').stdout)['preferences']
        assert persisted['Brightness'] == 42 and persisted['Shell'] == 'bash'
        dimmed = json.loads(run('state', 'working', '--dry-run', '--json').stdout)
        assert dimmed['program'].startswith('brightness 107\n')
        explicit = json.loads(run('state', 'working', '--brightness', '10', '--dry-run', '--json').stdout)
        assert explicit['program'].startswith('brightness 26\n')
        run('profiles', 'set', 'personal', '--state', 'working', '--pattern', 'solid-green', '--brightness', '80')
        run('settings', 'set', '--profile', 'personal', '--model', 'dot')
        profiled = json.loads(run('state', 'working', '--dry-run', '--json').stdout)
        assert '#00ff66' in profiled['program'].lower()
        built_in = json.loads(run('state', 'working', '--no-profile', '--dry-run', '--json').stdout)
        assert '#00e5ff' in built_in['program'].lower()
        run('settings', 'set', '--no-profile')
        target_default = Path(directory) / 'preferred'
        target_override = Path(directory) / 'override'
        for target_dir in (target_default, target_override):
            target_dir.mkdir()
            (target_dir / 'LEDS.LED').write_text('off')
        run('settings', 'set', '--device', str(target_default))
        run('state', 'done')
        assert '#00ff66' in (target_default / 'LEDS.LED').read_text()
        run('state', 'waiting', '--device', str(target_override))
        assert '#ff9900' in (target_override / 'LEDS.LED').read_text()
        assert '#00ff66' in (target_default / 'LEDS.LED').read_text()
        run('settings', 'set', '--device', str(Path(directory) / 'missing'))
        failed = subprocess.run([exe, 'state', 'error'], capture_output=True, env=child_env, timeout=10)
        assert failed.returncode != 0, 'Missing preferred output silently switched targets'
        before = settings_path.read_bytes()
        run('state', 'done', '--dry-run')
        assert before == settings_path.read_bytes()
        settings_path.write_text('{broken')
        failed = subprocess.run([exe, 'settings', 'show'], capture_output=True, env=child_env, timeout=10)
        assert failed.returncode != 0 and settings_path.read_text() == '{broken'
        run('settings', 'reset')
        checks = json.loads(run('doctor', '--json').stdout)
        assert all(check['Status'] != 'error' for check in checks)
        if os.name == 'nt' or os.environ.get('SIDEPULSE_NATIVE_VAULT_TESTS') == '1':
            token = 'a' * 64 + '_TestKey'
            child_env['SIDEPULSE_TEST_TOKEN'] = token
            run('link', 'import', 'iphone', '--token-env', 'SIDEPULSE_TEST_TOKEN')
            phones = run('link', 'list', '--json').stdout
            assert token not in phones
            assert json.loads(phones)[0]['IsDefault']
            blob = (Path(child_env['SIDEPULSE_NET_HOME']) / ('links.dpapi' if os.name == 'nt' else 'links.encrypted')).read_bytes()
            assert token.encode() not in blob
            run('link', 'rename', 'iphone', 'personal')
            run('link', 'default', 'personal')
            run('state', 'done', '--phone', 'default', '--dry-run')
            run('link', 'remove', 'personal')
            assert json.loads(run('link', 'list', '--json').stdout) == []
        target = Path(directory) / 'LEDS.LED'
        target.write_text('off')
        run('state', 'waiting', '--device', directory)
        assert '#ff9900' in target.read_text()
        config = Path(directory) / 'hooks.json'
        run('hook-config', '--exe', exe, '--output', str(config))
        hooks = json.loads(config.read_text())['hooks']
        assert 'permissionRequest' not in hooks and 'subagentStop' not in hooks
        assert 'exit 0' in hooks['preToolUse'][0]['powershell']
        assert 'exit 0' in hooks['preToolUse'][0]['bash']
        refused = subprocess.run([exe, 'hook-config', '--exe', exe, '--output', str(config)], capture_output=True)
        assert refused.returncode != 0
        run('settings', 'set', '--device', directory, '--brightness', '42')
        with open(Path(directory) / 'host.log', 'w') as log:
            host = subprocess.Popen([exe, 'host', '--plain'], stdout=log, stderr=log, env=child_env)
            try:
                # Repeated idempotent input accommodates host startup without a timing-only assertion.
                for attempt in range(80):
                    assert host.poll() is None, 'Host exited: ' + (Path(directory) / 'host.log').read_text()
                    payload = json.dumps({'sessionId': 'smoke', 'timestamp': attempt + 1})
                    if os.name == 'nt':
                        result = run('hook', 'userPromptSubmitted', input=payload)
                    else:
                        result = subprocess.run(['bash', '-c', hooks['userPromptSubmitted'][0]['bash']],
                                                input=payload, text=True, capture_output=True, timeout=10, env=child_env)
                        assert result.returncode == 0
                    assert not result.stdout and not result.stderr
                    if '#00e5ff' in target.read_text():
                        assert target.read_text().startswith('brightness 107\n')
                        break
                    time.sleep(0.1)
                else:
                    raise AssertionError('Host did not deliver the working state')
                competing = subprocess.run([exe, 'host', '--device', directory, '--plain'],
                                           text=True, capture_output=True, timeout=10, env=child_env)
                assert competing.returncode != 0, 'A second host must not take ownership'
                inspected = json.loads(run('target', 'inspect', '--json').stdout)
                assert inspected['Source'] == 'preferred' and Path(inspected['Target']).samefile(target), inspected
                run('write', '--device', directory, 'off')
                assert target.read_text().strip() == 'off'
                run('hook', 'agentStop', input=json.dumps({'sessionId': 'smoke', 'timestamp': 100, 'stopReason': 'end_turn'}))
                assert target.read_text().strip() == 'off', 'Host overwrote the manual hold'
                for _ in range(80):
                    if '#00ff66' in target.read_text():
                        break
                    time.sleep(0.1)
                else:
                    raise AssertionError('Host did not deliver the completed state')
                run('state', 'waiting', '--device', str(target))
                assert '#ff9900' in target.read_text()
                for _ in range(80):
                    if '#00ff66' in target.read_text():
                        break
                    time.sleep(0.1)
                else:
                    raise AssertionError('Host did not resume without another hook')
            finally:
                host.terminate()
                host.wait(timeout=10)
            # A forcibly terminated host must be restartable without manual socket cleanup.
            restarted = subprocess.Popen([exe, 'host', '--plain'], stdout=log, stderr=log, env=child_env)
            try:
                for attempt in range(30):
                    assert restarted.poll() is None, 'Restarted host exited: ' + (Path(directory) / 'host.log').read_text()
                    run('hook', 'userPromptSubmitted', input=json.dumps({'sessionId': 'restart', 'timestamp': 200 + attempt}))
                    if '#00e5ff' in target.read_text():
                        break
                    time.sleep(0.1)
                else:
                    raise AssertionError('Restarted host did not accept hook input')
            finally:
                restarted.terminate()
                restarted.wait(timeout=10)
    print('CLI, hook isolation, configuration and host/device smoke checks passed.')


if __name__ == '__main__':
    main()
