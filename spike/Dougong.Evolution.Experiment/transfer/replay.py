"""Reconstruct committed code from tool arguments and audit every diagnostic snippet."""
import json,hashlib,re
from pathlib import Path

def sha(s):return hashlib.sha256(s.encode()).hexdigest().upper()
def read(p):return json.loads(p.read_text())
def edit(source,tool,args):
    if tool=='replace_text':
        assert source.count(args['old_text'])==1;return source.replace(args['old_text'],args['new_text'],1)
    assert args['source_hash']==sha(source)
    lines=source.splitlines(keepends=True);starts=[];pos=0
    for l in lines:starts.append(pos);pos+=len(l)
    edits=args['edits'] if tool=='apply_edits' else [args]
    updated=source;newline='\r\n' if '\r\n' in source else '\r' if '\r' in source else '\n'
    for item in sorted(edits,key=lambda x:x['start_line'],reverse=True):
        first,last=item['start_line'],item['end_line'];end=starts[last] if last<len(starts) else len(source)
        text=item['new_text'].replace('\r\n','\n').replace('\r','\n').replace('\n',newline)
        if text and not text.endswith(('\n','\r')) and (end<len(source) or source.endswith(('\n','\r'))):text+=newline
        updated=updated[:starts[first-1]]+text+updated[end:]
    return updated

def replay(batch,row):
    path=Path(row['Directory']);task=read(path/'task-manifest.json')['Task'];target=Path(task['TargetBefore']['Path']).name;source=(batch/'controls'/row['Task']/'before'/target).read_bytes().decode();support='';calls={};round=0;events=[];contexts=0;pending=[];followups=[];writes=0
    for l in (path/'repair/session.jsonl').read_text().splitlines():
        if not l or l.startswith('#'):continue
        e=json.loads(l);v=e['Payload']
        if e['Kind']=='ModelResponse':round+=1
        if e['Kind']=='ToolCallStarted':calls[v['id']]=json.loads(v['arguments']) if isinstance(v['arguments'],str) else v['arguments']
        if e['Kind']!='ToolCallCompleted':continue
        c=json.loads(v.get('content') or '{}');tool=v['tool']
        if c.get('written') and tool in ['apply_edits','replace_lines','replace_text']:
            source=edit(source,tool,calls[v['id']]);assert sha(source)==c['sourceHash'];writes+=1
        context=c.get('diagnosticContext')
        if context is not None:
            assert row['Arm']=='context';contexts+=1;assert context['sourceHash']==sha(source)
            if context['status']=='available':
                seen=set();assert context['linesReturned']<=100 and context['charactersReturned']<=12000
                for snippet in context['snippets']:
                    assert snippet['file'] in ['ToolResourceGate.cs','IAgentTool.cs'];doc=source if snippet['file']=='ToolResourceGate.cs' else support;assert sha(doc)==snippet['sourceHash'];lines=re.split(r"\r\n|[\r\n\u0085\u2028\u2029]",doc)
                    for line in snippet['content'].split('\n'):
                        n,text=line.split(': ',1);n=int(n);assert 1<=n<=len(lines) and lines[n-1]==text,(row['Repeat'],snippet['file'],n,len(lines),repr(text),repr(lines[n-1] if n<=len(lines) else None));assert (snippet['file'],n) not in seen;seen.add((snippet['file'],n))
                assert len(seen)==context['linesReturned']
        compiled=None
        if tool=='build' and v['outcome']=='Succeeded' and not c.get('error'):compiled=c['ExitCode']==0
        if tool=='verify_examples' and c.get('Checks'):compiled=not any(x['Name']=='build' and not x['Passed'] for x in c['Checks'])
        if compiled is not None:
            current=sha(source)
            for prior in pending[:]:
                if prior['SourceHash']!=current:
                    followups.append(dict(prior,NextCompileRound=round,NextSourceHash=current,NextCompilationPassed=compiled));pending.remove(prior)
            events.append({'Round':round,'Tool':tool,'SourceHash':current,'Compiled':compiled,'ContextReturned':context is not None})
            if not compiled:pending.append({'DiagnosticRound':round,'SourceHash':current})
    assert sha(source)==read(path/'submission.json')['SourceHash']
    return {'Contexts':contexts,'CommittedEditsReplayed':writes,'CompileEvents':events,'FirstChangedHashCompileAfterDiagnostic':followups,'DiagnosticsWithNoLaterChangedHashCompile':pending}
