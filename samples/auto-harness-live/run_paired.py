"""Run development pairs once per sealed batch. Run from repository root."""
import fcntl, hashlib, json, os, signal, socket, subprocess, sys, time
from pathlib import Path
from verify_upstream_sources import verify


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def turn(port, workspace, prompt):
    deadline = time.monotonic() + 435
    with socket.create_connection(('127.0.0.1', port), timeout=435) as conn, conn.makefile('rb') as stream:
        def exchange(command, expected):
            conn.sendall((json.dumps(command)+'\n').encode())
            while True:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise TimeoutError()
                conn.settimeout(remaining)
                line = stream.readline()
                if not line:
                    raise EOFError()
                event = json.loads(line)
                if event['method'] == expected:
                    return event
                if event['method'] in ('approval/requested', 'error'):
                    raise RuntimeError(event['method'])
        session = exchange(dict(method='session/create', requestId='create', workspace=str(workspace)),
                           'session/opened')['snapshot']['id']
        return exchange(dict(method='turn/start', requestId='turn', sessionId=session, input=prompt),
                        'turn/completed')['status']


def attempt(home, host, env, pin, key, reuse):
    mode, role = ('memory', 'candidate') if reuse else ('cold', 'baseline')
    dest = home/'wall'/(key+'-'+mode)
    start_file, receipt = dest.with_suffix('.start'), dest.with_suffix('.json')
    if receipt.exists():
        return
    desktop = home/'.dougong-desktop'
    endpoint = desktop/'endpoint.json'
    status, state, error = -1, 'failed', None
    if start_file.exists():
        # The previous scheduler died. Dispatch is uncertain, so never replay it.
        start = int(start_file.read_text())
        error = 'SchedulerInterrupted'
    else:
        start = time.monotonic_ns()
        with start_file.open('x') as f:
            f.write(str(start))
        proc = None
        try:
            with dest.with_suffix('.log').open('x') as log:
                proc = subprocess.Popen(['dotnet', host, '--workspace', home], env=env, cwd=home,
                                        stderr=log, stdout=subprocess.DEVNULL)
            for _ in range(300):
                if proc.poll() is not None:
                    raise ChildProcessError()
                try:
                    info = json.loads(endpoint.read_bytes())
                    if info['pid'] == proc.pid:
                        break
                except (FileNotFoundError, json.JSONDecodeError):
                    pass
                time.sleep(.05)
            else:
                raise TimeoutError()
            state = turn(info['port'], home, '开发验收：@repository/'+role+'/'+key)
        except Exception as exc:
            error = type(exc).__name__
        finally:
            if proc is not None:
                proc.send_signal(signal.SIGINT)
                try:
                    status = proc.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    status = proc.wait()
                    error = 'ShutdownTimeout'
    end = time.monotonic_ns()
    folders = list(desktop.glob(f'auto-harness/service/*/repository-{mode}/{pin}/{key}/{role}'))
    names = {p.name for p in folders[0].iterdir()} if len(folders)==1 else set()
    if not names.intersection({'run.json','failure.json','preparation-failure.json'}):
        error = error or 'MissingTerminalReceipt'
    if state != 'completed' or status:
        error = error or 'HostFailure'
    timing = dict(id=key, reuse=reuse, digest=pin, start=start, end=end, seconds=(end-start)/1e9,
                  status=(status or -1) if error else 0, state=state, hostError=error)
    tmp = dest.with_suffix('.tmp')
    tmp.write_text(json.dumps(timing))
    tmp.replace(receipt)
    print(key, mode, state, status, error, round(timing['seconds'],2), sorted(names), flush=True)


def main(number, action):
    os.umask(0o077)
    base = Path('artifacts/upstream').resolve()
    home = base/('study-'+str(number))
    hostroot = Path((base/('hostpath'+str(number))).read_text().strip()).resolve()/'host'
    host = hostroot/'src/DougongDesktop.AgentHost/bin/Release/net11.0/DougongDesktop.AgentHost.dll'
    batch, seal = home/'batch.json', home/'seal.json'
    here = Path(__file__).resolve()
    files = [batch, home/'reference.json', home/'training.json', here,
             hostroot/'src/DougongDesktop.Framework/ChatEvolution.cs', *host.parent.glob('*.dll'),
             *here.parent.joinpath('upstream').glob('*.*')]
    if (here.parent/'upstream'/f'coverage{number}.json').exists():
        files.extend(here.parent/name for name in ('check_paired.py','verify_coverage.py','verify_upstream_sources.py','audit_cohort_history.py'))
    if action == 'seal':
        hashes = {str(p):sha(p) for p in files}
        with seal.open('x') as f:
            json.dump(hashes, f, indent=2)
    elif action != sha(seal):
        raise ValueError('Expected original seal digest')
    print('seal',sha(seal),flush=True)
    verify(home)
    if action == 'seal':
        return
    frozen = json.loads(seal.read_bytes())
    pin = frozen[str(batch)].upper()
    cfg = json.loads((Path.home()/'.dougong-desktop/provider-config.json').read_bytes())
    if cfg['model'] != 'glm-5.3-flash' or cfg['protocol'] != 'anthropic':
        raise ValueError('Provider changed')
    env = dict(os.environ, HOME=str(home), DOTNET_CLI_HOME=str(home),
               DOUGONG_SESSION_DIR=str(home/'.dougong-desktop/sessions'), DOUGONG_PROVIDER_MODEL=cfg['model'],
               DOUGONG_PROVIDER_PROTOCOL='anthropic', DOUGONG_PROVIDER_BASE=cfg['baseUrl'],
               DOUGONG_PROVIDER_KEY=cfg['apiKey'], DOUGONG_CHAT_QUALITY='1', DOUGONG_REPOSITORY_BATCH=str(batch),
               DOUGONG_REPOSITORY_SHA256=pin, DOUGONG_HARNESS_CAPTURE='1')
    (home/'wall').mkdir(exist_ok=True)
    with (base/(home.name+'.scheduler.lock')).open('a') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        for n in range(1,11):
            for reuse in ([False,True] if n%2 else [True,False]):
                if {str(p):sha(p) for p in files} != frozen:
                    raise ValueError('Frozen files changed')
                attempt(home, host, env, pin, 'issue-'+str(n), reuse)


if __name__ == '__main__':
    main(int(sys.argv[1]), sys.argv[2])
