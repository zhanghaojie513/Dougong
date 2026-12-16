"""Render macOS launchd jobs. The service account resolves its own Dougong provider."""
import argparse
import json
import os
from pathlib import Path
import plistlib
import shutil
import subprocess
import tempfile
import time
import uuid


def jobs(cli, root, backup, output, label):
    dotnet = shutil.which('dotnet')
    if not dotnet or not cli.is_file() or not root.is_dir() or not backup.is_dir():
        raise ValueError('Need a built CLI, service root, and provisioned backup directory')
    if root == backup or root in backup.parents or backup in root.parents:
        raise ValueError('Use an independent backup destination')
    for verb in ('watch', 'backup'):
        name = label + '.' + verb
        args = [dotnet, str(cli), 'harness', verb, str(root)]
        opts = dict(KeepAlive=True, ThrottleInterval=15)
        if verb == 'backup':
            args.append(str(backup))
            opts = dict(StartInterval=900)
        yield dict(Label=name, ProgramArguments=args, RunAtLoad=True, Umask=0o077,
                   StandardOutPath=str(output/(name+'.out')), StandardErrorPath=str(output/(name+'.err')), **opts)


def save(output, job):
    path = output/(job['Label'] + '.plist')
    with path.open('xb') as f:
        plistlib.dump(job, f)
    return path


def drill(cli):
    # Only register unique temporary test jobs, never the operator's service.
    domain = f'gui/{os.getuid()}'
    label = 'io.dougong.drill.' + uuid.uuid4().hex
    with tempfile.TemporaryDirectory() as tmp:
        folder = Path(tmp)
        root, backup = folder/'service', folder/'copy'
        root.mkdir()
        backup.mkdir()
        loaded = []
        def wait_for(f, count):
            for _ in range(150):
                if f.exists() and len(f.read_text().splitlines()) >= count:
                    return json.loads(f.read_text().splitlines()[-1])
                time.sleep(.25)
            raise RuntimeError(f'Job did not start: {f.name}')
        try:
            for job in jobs(cli, root, backup, folder, label):
                verb = job['Label'].split('.')[-1]
                if verb == 'watch':
                    job['EnvironmentVariables'] = dict(DOUGONG_PROVIDER_BASE='http://127.0.0.1:1',
                        DOUGONG_PROVIDER_PROTOCOL='anthropic', DOUGONG_PROVIDER_MODEL='offline-drill')
                    job['ThrottleInterval'] = 2
                subprocess.run(['launchctl','bootstrap',domain,save(folder, job)], check=True)
                target = domain + '/' + job['Label']
                loaded.append(target)
                log = Path(job['StandardOutPath'])
                first = wait_for(log, 1)
                if verb == 'watch':
                    wait_for_archive = Path(job['StandardErrorPath'])
                    for _ in range(80):
                        if wait_for_archive.exists() and 'archive ' in wait_for_archive.read_text():
                            break
                        time.sleep(.1)
                    else:
                        raise RuntimeError('Missing archive')
                    subprocess.run(['launchctl','kill','SIGTERM',target], check=True)
                    again = wait_for(log, 2)
                    if again != first or again['Stage'] != 'Monitoring':
                        raise RuntimeError('Unexpected restart')
                    print('watch restarted', again)
                else:
                    subprocess.run(['dotnet',cli,'harness','restore',backup,folder/'recovered',first['head']],check=True)
                    print('backup and restore passed')
        finally:
            for target in reversed(loaded):
                subprocess.run(['launchctl','bootout',target], check=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('cli', type=Path)
    parser.add_argument('--drill', action='store_true')
    parser.add_argument('--render', nargs=3, type=Path, metavar=('ROOT','BACKUP','OUTPUT'))
    args = parser.parse_args()
    if args.drill:
        drill(args.cli.resolve())
    elif args.render:
        root, backup, output = [p.resolve() for p in args.render]
        output.mkdir(mode=0o700, parents=True, exist_ok=False)
        for job in jobs(args.cli.resolve(), root, backup, output, 'io.dougong.inventory'):
            print(save(output,job))
    else:
        parser.error('Select --drill or --render')
