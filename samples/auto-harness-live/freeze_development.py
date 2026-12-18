"""Reconstruct the consumed review manifest from Git, without model requests."""
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

commit = 'f58ccc875e528bf7e5380e07c45e5c25bd3392e7'
files = [
    ('Agent/SessionSearch',75), ('Mcp/McpResourceCatalog',120),
    ('Acp/AcpElicitationTool',194), ('Agent/SessionRecovery',26),
    ('Agent/AskUser',169), ('Agent/ProjectDecisionMemory',137),
    ('Agent/TaskContextAssembler',37), ('Agent/SkillDiscovery',533),
    ('Agent/TaskHandoffDraftBuilder',18), ('Cli/Terminal/LineEditor',298),
    ('Ai/HttpClientChatClient',144), ('Ai/OpenAiResponsesFormat',93),
    ('Agent/WorkspaceInstructionsSection',167), ('Agent/LoopAgentRuntime',436),
]


def sha(text):
    return hashlib.sha256(text.encode()).hexdigest().upper()


items = []
for name, number in files:
    path = 'src/Dougong.'+name+'.cs'
    source = subprocess.check_output(['git','show',commit+':'+path]).decode()
    lines = source.split('\n')
    old = lines[number-1]
    if 'string.Join(' in old:
        new = re.sub(r'string\.Join\("(.+?)",', r"string.Join('\1',", old)
        instruction = 'Replace only the one-character string separator of string.Join with a C# char literal. Preserve all surrounding code.'
    else:
        new = re.sub(r'var (\w+) = new (List<.+>)\(\);', r'\2 \1 = [];', old)
        instruction = 'Modernize this empty list initialization using the explicit original List<T> type (preserve all existing type arguments) and C# collection expression []. Keep the local variable name and spacing.'
    if old == new:
        raise ValueError(path)
    lines[number-1] = new
    items.append(dict(File=path, Line=number, Instruction=instruction, Source=source,
                      ReviewLine=new.rstrip('\r'), ExpectedSha256=sha('\n'.join(lines))))
manifest = json.dumps(items, ensure_ascii=False)
if sha(manifest) != 'FDB3D588A60B525C19F88D185411E33F73004A050AE2F0990D2F88B9709BFA02':
    raise ValueError('Frozen review batch changed')
out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=False)
(out/'manifest.json').write_bytes(manifest.encode())
meta = dict(commit=commit, digest=sha(manifest), split=['holdout']*2+['development']*10+['restart']*2)
(out/'freeze.json').write_bytes(json.dumps(meta).encode())
print(meta)
