"""Replay only logged edits and diagnose two formal gate trials; no compilation or model calls."""
import argparse
import hashlib
import json
from pathlib import Path
import re


def read(path): return json.loads(path.read_text())
def sha(text): return hashlib.sha256(text.encode() if isinstance(text,str) else text).hexdigest().upper()
def seconds(value):
    h,m,s=value.split(':');return int(h)*3600+int(m)*60+float(s)

def edited(source,tool,args):
    if tool=='replace_text':
        assert source.count(args['old_text'])==1
        return source.replace(args['old_text'],args['new_text'],1)
    assert sha(source)==args['source_hash']
    starts=[m.start() for m in re.finditer(r'(?m)^',source) if m.start()<len(source)]
    edits=args['edits'] if tool=='apply_edits' else [args]
    newline='\r\n' if '\r\n' in source else '\r' if '\r' in source else '\n'
    result=source
    for edit in sorted(edits,key=lambda e:e['start_line'],reverse=True):
        first,last=edit['start_line'],edit['end_line'];assert 1<=first<=last<=len(starts)
        end=starts[last] if last<len(starts) else len(source)
        text=edit['new_text'].replace('\r\n','\n').replace('\r','\n').replace('\n',newline)
        if text and not text.endswith(('\n','\r')) and (end<len(source) or source.endswith(('\n','\r'))):text+=newline
        result=result[:starts[first-1]]+text+result[end:]
    return result

def diagnose(batch):
    manifest=read(batch/'manifest.json');report=read(batch/'report.json');assert report['Complete'] and manifest['CorpusSet']=='expanded.v1'
    trials=[t for t in report['Trials'] if t['Task']=='workspace-gates'];assert len(trials)==2
    for name in ['HistoricalRepairTools.cs','HistoricalSubmission.cs','HistoricalWorkflow.cs','HistoricalAtomicEdits.cs']:
        assert (batch/'experiment-source'/name).read_bytes()==(Path(__file__).resolve().parents[1]/name).read_bytes()
    output=batch/'gate-budget-diagnosis';output.mkdir(exist_ok=True)
    rows=[];inputs={}
    initial=(batch/'controls/workspace-gates/before/ToolResourceGate.cs').read_bytes().decode()
    assert '\r' not in initial,'This replay uses the observed LF fixture, not a generic C# string-offset engine'
    for trial in trials:
        path=Path(trial['Directory']);repeat=trial['Repeat'];snapshots=output/('repeat-'+str(repeat));snapshots.mkdir(exist_ok=True)
        records=[json.loads(l) for l in (path/'repair/session.jsonl').read_text().splitlines() if l and not l.startswith('#')]
        inputs[str(path/'repair/session.jsonl')]=sha((path/'repair/session.jsonl').read_bytes())
        events=[json.loads(l) for l in (path/'repair/events.jsonl').read_text().splitlines()]
        durations={e['Result']['InvocationId']:seconds(e['Result']['ExecutionElapsed']) for e in events if isinstance(e.get('Result'),dict) and 'InvocationId' in e['Result'] and 'ExecutionElapsed' in e['Result']}
        source=initial;statehash=sha(source);round_number=0;calls={};rounds=[];verifications=[];builds=[];writes=[];revisits=[];seen={statehash:0}
        (snapshots/'round-00.cs.txt').write_bytes(source.encode())
        for record in records:
            v=record['Payload']
            if isinstance(v,str):
                try:v=json.loads(v)
                except json.JSONDecodeError:continue
            if record['Kind']=='ModelResponse':
                round_number+=1;request_path=path/'repair'/f'request-{round_number:02}.json';request=read(request_path);inputs[str(request_path)]=sha(request_path.read_bytes())
                hint=request['Messages'][-1]['Text'];assert 'verify_examples already builds' in hint
                used=int(re.search(r'Verification calls used: (\d+)/2',hint).group(1));assert used==len(verifications)
                assert statehash in hint
                row={'Round':round_number,'SourceHashBefore':statehash,'PublicVerificationSlotsBefore':2-used,'BuildSlotsBefore':2-len(builds),'RequestsRemainingAfter':12-round_number,'Tools':[c['tool'] for c in v['calls']],'Results':[]};rounds.append(row)
                for call in v['calls']:calls[call['id']]=call
            if record['Kind']!='ToolCallCompleted':continue
            call=calls[v['id']];tool=call['tool'];content=json.loads(v['content']) if v.get('content') else {}
            result={'Tool':tool,'Outcome':v['outcome'],'ExecutionSeconds':durations.get(v['id']), 'SourceHashBefore':statehash}
            if tool in ['apply_edits','replace_text','replace_lines']:
                if content.get('written'):
                    source=edited(source,tool,call['arguments']);statehash=sha(source);assert statehash==content['sourceHash']
                    (snapshots/f'round-{round_number:02}.cs.txt').write_bytes(source.encode())
                    writes.append({'Round':round_number,'SourceHash':statehash})
                    if statehash in seen:revisits.append({'Round':round_number,'MatchesWrittenRound':seen[statehash],'SourceHash':statehash})
                    seen[statehash]=round_number
                else:
                    assert content.get('sourceHash',statehash)==statehash
                    result.update(Error=content.get('error'),SyntaxCodes=sorted({d['code'] for d in content.get('diagnostics',[])}))
                result.update(Written=bool(content.get('written')),SourceHashAfter=statehash)
            if tool in ['build','verify_examples']:
                checks=content.get('Checks',[])
                text='\n'.join(c.get('Actual','') for c in checks) if tool=='verify_examples' else content.get('Output','')
                # Execution's record uses camelCase? Preserve a fallback from its actual field spelling.
                if tool=='build' and not text:text=content.get('output','')
                codes=sorted(set(re.findall(r'error (CS\d+):',text)))
                result.update(CompilerCodes=codes,SourceHash=statehash)
                if tool=='verify_examples':
                    assert content['SourceHash']==statehash
                    item={'Round':round_number,'SourceHash':statehash,'CompilerCodes':codes,'CompilerFailed':any(c['Name']=='build' and not c['Passed'] for c in checks),'BehaviorChecksRun':sum(c['Name']!='build' for c in checks),'Checks':len(checks),'Passed':sum(c['Passed'] for c in checks)}
                    verifications.append(item);result.update(item)
                else:builds.append({'Round':round_number,'SourceHash':statehash,'CompilerCodes':codes,'ResultKeys':list(content)})
            rounds[-1]['Results'].append(result)
        submission=read(path/'submission.json');assert sha(source)==submission['SourceHash']
        assert source.encode()==(path/'handoff/source.cs').read_bytes()
        exact=[v for v in verifications if v['SourceHash']==statehash]
        total=read(path/'report.json')
        row={'Repeat':repeat,'Status':trial['Status'],'RequestsUsed':round_number,'RequestsUnused':12-round_number,'SecondsUsed':submission['ElapsedSeconds'],'SecondsUnused':180-submission['ElapsedSeconds'],'IndependentBuildsUsed':len(builds),'IndependentBuildsUnused':2-len(builds),'PublicVerificationsUsed':len(verifications),'PublicVerificationsUnused':2-len(verifications),'BehaviorChecksObservedByModel':sum(v['BehaviorChecksRun'] for v in verifications),'FinalSourceHash':statehash,'FinalHashHasPublicRecord':bool(exact),'FinalHashPublicRecords':exact,'FinalPublicPass':total['PublicPassForFinalSource'],'FinalFailures':[c['Name'] for c in total['Checks'] if not c['Passed']],'Writes':writes,'RevisitedHashes':revisits,'Verifications':verifications,'IndependentBuilds':builds,'Rounds':rounds,'ModelElapsedSecondsFromLedger':sum(seconds(u['Elapsed']) for u in submission['Usage'])}
        rows.append(row)
    assert rows[0]['RequestsUsed']==11 and rows[1]['RequestsUsed']==12
    assert all(r['BehaviorChecksObservedByModel']==0 for r in rows)
    assert not rows[0]['FinalHashHasPublicRecord'] and rows[1]['FinalHashHasPublicRecord']
    assert rows[1]['RevisitedHashes']==[{'Round':10,'MatchesWrittenRound':6,'SourceHash':rows[1]['FinalSourceHash']}]
    result={'Schema':'gate-budget-diagnosis.v1','AnalyzerHash':sha(Path(__file__).read_bytes()),'InputHashes':inputs,'Scope':'Two formal workspace-gates trials only; excluded calibration, reserved evaluation and reference fixed implementation not used. No model calls, builds or protocol changes.','SourceReplaysVerifiedAgainstLoggedHashes':True,'Trials':rows,'Confirmed':['Four verify_examples calls all stopped at compilation and consumed all four public verification slots.','Trial 1 final code had no public record; trial 2 final hash was already known to fail compilation, then revisited.','Neither trial exhausted wall time; both submitted normally.','Current reminder favors verify_examples because it builds; its counter is incremented before compilation succeeds.'],'Hypothesis':'Allocation of compile repair vs behavioral feedback may contribute; no causal effect or benefit of a new policy established.'}
    (output/'diagnosis.json').write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n')
    for row in rows:
        print(json.dumps({k:row[k] for k in ['Repeat','RequestsUsed','RequestsUnused','SecondsUsed','SecondsUnused','IndependentBuildsUsed','IndependentBuildsUnused','PublicVerificationsUsed','BehaviorChecksObservedByModel','FinalHashHasPublicRecord','RevisitedHashes','IndependentBuilds','ModelElapsedSecondsFromLedger']},ensure_ascii=False,indent=2))
    print('DIAGNOSIS:',output/'diagnosis.json')

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('batch',type=Path);diagnose(parser.parse_args().batch)
