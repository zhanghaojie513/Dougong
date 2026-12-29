"""Execute a declared public Python entry in the existing isolated checker process."""
import contextlib
import importlib
import io
import json
from pathlib import Path
import re
import sys


def split_entry(entry):
    if not isinstance(entry, str) or not re.fullmatch(r'[A-Za-z]\w*(?:\.[A-Za-z]\w*)*:[A-Za-z]\w*', entry):
        raise ValueError('Expected a public module:callable')
    return entry.split(':')


def resolve(path, entry):
    module, name = split_entry(entry)
    root = Path(path.parts[0]).resolve()
    if not root.is_relative_to(Path.cwd()) or not path.resolve().is_relative_to(root):
        raise ValueError('Entry outside pinned tree')
    sys.path[:0] = [str(root / 'src'), str(root)]
    if module == 'mpmath':
        # Git snapshots of mpmath lack the installed distribution metadata.
        from importlib import metadata
        version = metadata.version
        metadata.version = lambda package: '0.0.dev0' if package == 'mpmath' else version(package)
    package = importlib.import_module(module)
    if not getattr(package, '__file__', None) or not Path(package.__file__).resolve().is_relative_to(root):
        raise ValueError('Public module outside pinned tree')
    if hasattr(package, '__all__') and name not in package.__all__:
        raise ValueError('Entry is not publicly exported')
    fn = getattr(package, name)
    if not callable(fn):
        raise ValueError('Public entry is not callable')
    return fn


def call(fn, entry, sample):
    if isinstance(sample, list):
        args, kwargs = sample, {}
    elif (isinstance(sample, dict) and set(sample) == {'args', 'kwargs'}
          and isinstance(sample['args'], list) and isinstance(sample['kwargs'], dict)):
        args, kwargs = sample['args'], sample['kwargs']
    else:
        raise ValueError('Malformed public entry input')
    try:
        result = fn(*args, **kwargs)
        if hasattr(result, '__next__'):
            result = list(result)
    except Exception as exc:
        return '!' + type(exc).__name__
    if entry == 'mpmath:zeta':
        result = float(result)
    # Existing references encode exceptions as !ClassName. Reject collisions.
    if isinstance(result, str) and result.startswith('!'):
        raise ValueError('Reserved exception marker in API result')
    return result


if __name__ == '__main__':
    path, entry = sys.argv[1:]
    samples = json.load(sys.stdin)
    with contextlib.redirect_stdout(io.StringIO()):
        fn = resolve(Path(path), entry)
        outputs = [call(fn, entry, sample) for sample in samples]
    print(json.dumps(outputs, allow_nan=False))
