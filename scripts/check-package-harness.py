"""Local CLI integration test. Only the provider is a fixture, no external traffic."""
import hashlib
import http.server
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import zipfile

ROOT = Path(__file__).resolve().parents[1]
CLI = ROOT / 'src/Dougong.Cli/bin/Release/net11.0/Dougong.Cli.dll'


class Provider(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        assert body['thinking']['type'] == 'disabled'
        messages = body['messages']
        tool = False
        if not body.get('tools'):
            payload = messages[-1]['content']
            data = json.loads(payload if isinstance(payload, str) else payload[0]['text'])
            evidence = data['request']['observations'][0]['evidenceId']
            text = json.dumps(dict(diagnosis='Transcription mismatch', hypothesis='Deliver the inventory directly',
                                   evidenceIds=[evidence], workflow=dict(resultTool='inspect_package')))
        elif self.server.fault:
            text = 'unavailable'
        else:
            tool = 'tool_result' not in json.dumps(messages)
            text = '{}'
        block = dict(type='tool_use', id='call1', name='inspect_package', input={}) if tool else dict(type='text', text='')
        delta = dict(type='input_json_delta', partial_json='{}') if tool else dict(type='text_delta', text=text)
        events = [dict(type='message_start', message=dict(usage=dict(input_tokens=100))),
                  dict(type='content_block_start', index=0, content_block=block),
                  dict(type='content_block_delta', index=0, delta=delta),
                  dict(type='content_block_stop', index=0),
                  dict(type='message_delta', delta=dict(stop_reason='tool_use' if tool else 'end_turn'),
                       usage=dict(output_tokens=20)), dict(type='message_stop')]
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        time.sleep(.04)
        for event in events:
            self.wfile.write(('data: ' + json.dumps(event) + '\n\n').encode())


def check(temp, server):
    env = dict(os.environ, DOUGONG_PROVIDER_BASE=f'http://127.0.0.1:{server.server_port}',
               DOUGONG_PROVIDER_MODEL='fixture', DOUGONG_PROVIDER_PROTOCOL='anthropic',
               DOUGONG_PROVIDER_KEY='local-fixture')
    root = temp / 'service'

    def cli(verb, *args, code=0, directory=root):
        result = subprocess.run(['dotnet', CLI, 'harness', verb, directory, *args], env=env,
                                capture_output=True, text=True, timeout=60)
        assert result.returncode == code, (verb, result.returncode, result.stdout, result.stderr)
        return json.loads(result.stdout) if verb != 'reserve' and code == 0 else result.stdout

    packages = []
    for i in range(12):
        path = temp / f'p{i}.nupkg'
        with zipfile.ZipFile(path, 'w') as package:
            package.writestr('README.md', str(i))
        packages.append(path)
    for p in packages[:2]:
        cli('reserve', p)
    cli('export', packages[0], code=1)
    for p in packages[2:]:
        assert not cli('export', p, code=3)
    result = cli('once')
    assert result['Stage'] == 'Promoted' and result['Revision'] == 2, result
    assert cli('once')['Stage'] == 'Monitoring'
    assert len(list((root/'store/runs').iterdir())) == 1
    copy = temp / 'backup'
    copy.mkdir()
    first = cli('backup', copy)
    assert cli('backup', copy) == first
    cli('restore', root, first['head'], directory=copy, code=1)
    cli('restore', temp/'bad', '0'*64, directory=copy, code=1)
    assert not (temp/'bad').exists()
    shutil.rmtree(root)
    assert cli('restore', root, first['head'], directory=copy)['revision'] == 2
    assert cli('once')['Stage'] == 'Monitoring'
    assert len(list((root/'store/runs').iterdir())) == 1
    for p in packages[2:9]:
        assert cli('export', p)['sha512']
    server.fault = True
    for p in packages[9:]:
        assert not cli('export', p, code=3)
    result = cli('once')
    assert result['Stage'] == 'RolledBack' and result['Revision'] == 3, result
    assert cli('once')['Stage'] == 'Monitoring'
    assert cli('backup', copy)['snapshots'] > first['snapshots']
    shutil.rmtree(root)
    audit = cli('verify', directory=copy)
    assert audit['snapshots'] >= 3
    cli('verify', '0'*64, directory=copy, code=1)
    assert cli('verify', audit['head'], directory=copy) == audit
    subprocess.run([sys.executable, ROOT/'scripts/audit-package-harness.py', copy/'archive', '--head', audit['head']], check=True)
    assert cli('restore', root, audit['head'], directory=copy)['revision'] == 3
    assert cli('once')['Stage'] == 'Monitoring'
    obj = copy/'archive/objects'/hashlib.sha256(packages[0].read_bytes()).hexdigest().upper()
    obj.write_bytes(b'broken')
    cli('verify', directory=copy, code=1)
    cli('restore', temp/'corrupt', audit['head'], directory=copy, code=1)
    assert not (temp/'corrupt').exists() and not list(temp.glob('*.restore-*'))
    print('PASS: promotion, restart, verified exports, fault rollback, offline archive and corruption detection')


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    with tempfile.TemporaryDirectory() as temp, http.server.ThreadingHTTPServer(('127.0.0.1', 0), Provider) as server:
        server.fault = False
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            check(Path(temp), server)
        finally:
            server.shutdown()
