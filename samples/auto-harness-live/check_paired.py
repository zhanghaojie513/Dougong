"""Offline rehearsal for trusted, locally frozen Python repository studies."""
import json
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from run_paired import sha, verify
from verify_coverage import audit_projection


def execute(command, directory):
    return subprocess.run([command['Executable'], *command['Arguments']], cwd=directory,
                          capture_output=True, timeout=command.get('TimeoutSeconds',15))


def check(home, seal):
    if sha(home/'seal.json') != seal:
        raise ValueError('Unexpected study seal')
    verify(home)
    manifest = home/'batch.json'
    tasks = json.loads(manifest.read_bytes())['Tasks']
    refs = json.loads((home/'reference.json').read_bytes())
    if len(tasks) != 14 or len(refs) != len(tasks) or {t['Id'] for t in tasks} != set(refs):
        raise ValueError('Incomplete study')
    for task in tasks:
        key, plan = task['Id'], task['Plan']
        syntax, smoke, *neighbors = plan['PreflightChecks']
        behavior, = plan['Checks']
        with TemporaryDirectory() as directory:
            def git(*args):
                subprocess.run(['git', '-C', directory, *args], check=True, timeout=60)

            git('clone', '--no-hardlinks', '-q', plan['Repository'], '.')
            git('checkout', '--quiet', '--detach', plan['BaseCommit'])
            if any(execute(command, directory).returncode for command in (syntax, smoke)):
                raise ValueError(f'{key} failed clean preflight')
            result = execute(behavior, directory)
            if result.returncode != 10 or json.loads(result.stdout) != refs[key]['before']:
                raise ValueError(f'{key} did not reproduce baseline')
            case = json.loads(smoke['Arguments'][-1])
            path = Path(directory)/case['path']
            if not path.resolve().is_relative_to(Path(directory).resolve()):
                raise ValueError('Unexpected smoke path')
            for neighbor in [*neighbors,*plan.get('NonTargetChecks',[])]:
                control=json.loads(neighbor['Arguments'][-1])
                if 'Protects' in neighbor:
                    site=neighbor['Protects']
                    if (site['Path'],site['Name'])!=(control['path'],control['api']):
                        raise ValueError(f'{key} mismatched protected check')
                sibling=Path(directory)/control['path']
                if not sibling.resolve().is_relative_to(Path(directory).resolve()) or execute(neighbor,directory).returncode:
                    raise ValueError(f'{key} invalid neighbor baseline')
                original=sibling.read_bytes()
                with sibling.open('a') as stream:
                    stream.write(f"\ndef {control['api']}(*args, **kwargs): raise AssertionError()\n")
                if not execute(neighbor,directory).returncode:
                    raise ValueError(f'{key} changed neighbor accepted')
                sibling.write_bytes(original)
            path.write_text('def unfinished(')
            git('add', '--', case['path'])
            if not execute(syntax, directory).returncode:
                raise ValueError(f'{key} broken syntax passed')
            path.write_text(f"def {case['api']}(*args, **kwargs): raise AssertionError()")
            git('add', '--', case['path'])
            if execute(syntax, directory).returncode or not execute(smoke, directory).returncode:
                raise ValueError(f'{key} broken behavior passed')
    output = subprocess.run(['dotnet','run','--project','samples/auto-harness-live','-c','Release','--no-restore',
                    '--','repository-ready',manifest,sha(manifest),str(len(tasks))],check=True,text=True,stdout=subprocess.PIPE).stdout
    print(output,end="")
    audit_projection(home,output)


if __name__ == '__main__':
    check(Path(sys.argv[1]).resolve(), sys.argv[2])
