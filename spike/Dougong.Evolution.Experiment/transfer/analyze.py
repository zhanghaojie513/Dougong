"""Audit the revised gate development baseline. No model calls or candidate proposals."""
import argparse
from collections import Counter,defaultdict
import hashlib
import json
from pathlib import Path
import re
from replay import replay


def read(p): return json.loads(p.read_text())
def sha(value): return hashlib.sha256(value.encode() if isinstance(value,str) else value).hexdigest().upper()
def canonical(value): return json.dumps(value,sort_keys=True,ensure_ascii=False)

def analyze(directory):
    m=read(directory/'manifest.json');r=read(directory/'report.json');catalog=read(directory/'catalog.json');plan=read(directory/'transfer-plan.json')
    assert m['CorpusSet']=='expanded-transfer.v1' and m['Split']==r['Split']=='development' and m['Repeats']==r['Repeats']==2
    assert m['CandidateHash']=='F845D1963DDC04F0C361A713E6F6D153969A23019E2F6FC4AE6C20F97A0E2462' and r['Complete'] and r['ExpectedTrials']==len(r['Trials'])==16
    assert sha((directory/'catalog.json').read_bytes())==m['CatalogSha256']==plan['CatalogHash']
    tasks={t['Id']:t for t in catalog['Tasks'] if t['Split']=='development'}
    assert set(tasks)==set(plan['Tasks'])=={'manifest-snapshot','workspace-gates','resource-base','terminal-margin'}
    assert len(catalog['Tasks'])==6 and catalog['FixtureRevision']==2
    assert plan['ExpectedTrials']==16 and plan['ExpectedPairs']==8 and plan['CandidateHash']==m['CandidateHash']
    provenance=read(directory/'candidate-provenance.json')
    assert provenance['SkillHash']==m['CandidateHash'] and provenance['ParentSkillHash']==m['SkillHash']
    assert provenance['Schema']=='corpus-candidate.v1' and provenance['Model']=='mimo-v2.6-flash' and provenance['Split']=='development'
    assert sha((directory/'candidate-evidence.json').read_bytes())==plan['EvidenceHash']==provenance['EvidenceHash']
    for t in tasks.values():assert sha((directory/'driver-snapshot'/(t['Id']+'.cs.txt')).read_bytes())==t['DriverSha256']
    assert [t['Id'] for t in m['Tasks']]==list(tasks)
    assert all(t['Split']=='development' for t in m['Tasks'])
    assert [(t['Task'],t['Repeat'],t['Arm']) for t in r['Trials']]==[(task,n,a) for task in tasks for n in [1,2] for a in (['baseline','candidate'] if n==1 else ['candidate','baseline'])]
    assert read(directory/'controls.json')['Passed'] and all(c['Passed'] for c in read(directory/'tool-checks.json'))
    skill=(directory/'baseline.SKILL.md').read_text();assert sha(skill)==m['SkillHash']==plan['ParentSkillHash']=='2F9C18A83DD2E4C0DE3F0A33BEDD831C6BE8D8CC01B104B56CB56DCEBA64F004'
    body=skill[skill.index('\n---',3)+4:].rstrip();desc=next(l.removeprefix('description: ') for l in skill.splitlines() if l.startswith('description: '))
    rendered='<skill_content name="repository-repair">\n'+desc+'\n\n'+body+'\n</skill_content>'
    for field,name in [('RunnerHash','Dougong.Evolution.Experiment.dll'),('AgentHash','Dougong.Agent.dll'),('AiHash','Dougong.Ai.dll'),('SyntaxParserHash','Microsoft.CodeAnalysis.CSharp.dll'),('SyntaxCoreHash','Microsoft.CodeAnalysis.dll')]:
        assert sha((directory/'runner-snapshot'/name).read_bytes())==m[field],field
    skills={arm:(directory/(arm+'.SKILL.md')).read_text() for arm in ['baseline','candidate']}
    assert sha(skills['candidate'])==m['CandidateHash']
    original=read(directory/'prior-catalog.json')
    assert sha((directory/'prior-catalog.json').read_bytes())==catalog['ExcludedPriorCatalogHash']
    reserved=[t for t in catalog['Tasks'] if t['Split']!='development']+[t for t in original['Tasks'] if t['Split']=='final-holdout']
    markers=[t['Id'] for t in reserved]+[Path(t['TargetBefore']['Path']).name for t in reserved]+[c for t in reserved for cases in t['Cases'].values() for c in cases if '-' in c]
    rows=[];profile=None;initial={};http=Counter();input_hashes={'report.json':sha((directory/'report.json').read_bytes())}
    for trial in r['Trials']:
        assert trial['Arm'] in ['baseline','candidate'];path=Path(trial['Directory']);target=Path(tasks[trial['Task']]['TargetBefore']['Path']).name
        scored=trial['Status'] in ['passed','task-failed'];row=dict(trial,Scored=scored)
        if trial['Status']=='adapter-infrastructure-failed':
            row.update(Category='adapter-infrastructure-failure',ToolErrors=[],FailurePatterns=[],Requests=len(list((path/'repair').glob('request-*.json'))),Seconds=None,BehaviorFeedback=False);rows.append(row);continue
        p=read(path/'model-profile.json')
        assert p['DiagnosticContextPolicy']=='none' and p['FinalRequestPolicy']=='advisory.v1'
        assert p.pop('SkillHash')==sha(skills[trial['Arm']])
        if profile is None:profile=p
        assert p['CompilationPolicy']=='syntax-only.v1' and p['WorkflowCondition']=='current'
        assert p==profile and p['Model']=='mimo-v2.6-flash' and p['ThinkingMode']=='disabled'
        for field in ['SystemHash','WorkflowVersion','WorkflowPolicyHash','SubmissionPolicy','SyntaxPolicy','WireArgumentPolicy','EditPolicy','Seconds','Rounds','ModelCalls','PublicVerifications']:assert p[field]==m[field]
        skill=skills[trial['Arm']];body=skill[skill.index('\n---',3)+4:].rstrip();desc=next(l.removeprefix('description: ') for l in skill.splitlines() if l.startswith('description: '));rendered='<skill_content name="repository-repair">\n'+desc+'\n\n'+body+'\n</skill_content>'
        assert (path/'repair/skills/repository-repair/SKILL.md').read_text()==skill
        requests=sorted((path/'repair').glob('request-*.json'));sub=read(path/'submission.json');result=read(path/'report.json')
        assert len(requests)==len(sub['Usage'])<=12
        assert sub['Outcome']==trial['Outcome'] and result['Status']==trial['Status']
        if requests:
            first=read(requests[0]);text=canonical(first);assert initial.setdefault(trial['Task'],text)==text
            assert sha(first['Messages'][0]['Text'])==m['SystemHash']
            assert first['Tools']==first['AdditionalProperties']['dougong.toolDeclarations']
            task_manifest=read(path/'task-manifest.json')
            assert task_manifest['Arm']==trial['Arm'] and task_manifest['Repeat']==trial['Repeat'] and task_manifest['SkillHash']==sha(skills[trial['Arm']])
            assert task_manifest['Task']==tasks[trial['Task']] and sha(first['Messages'][1]['Text'])==task_manifest['ContractHash']
        for file in requests:
            text=canonical(read(file));assert not any(marker in text for marker in markers),'Reserved identifier entered model request'
            assert not re.search(r'tp-[a-z0-9]{35,}',text),'Credential pattern in request'
        transport=[]
        for file in sorted((path/'repair').glob('transport-*.json')):
            t=read(file);http[str(t.get('HttpStatus'))]+=1
            assert t.get('SentThinkingType') in [None,'disabled'] and t.get('RequestedMaxTokens') in [None,8192]
            transport.append({'HttpStatus':t.get('HttpStatus'),'End':t.get('End'),'HasTerminalSignal':t.get('HasTerminalSignal'),'ErrorType':t.get('ErrorType')})
        records=[json.loads(l) for l in (path/'repair/session.jsonl').read_text().splitlines() if l and not l.startswith('#')]
        session_hash=sha((path/'repair/session.jsonl').read_bytes());input_hashes[str(path/'repair/session.jsonl')]=session_hash
        source=tasks[trial['Task']]['TargetBefore']['Sha256'];initial_source=source;last_pass=None;verify_calls=0;build_executions=0;verify_executions=0
        policy=(directory/'current-policy.txt').read_text();assert sha(policy)==m['WorkflowPolicyHash']
        round_number=0;tool_errors=[];verifications=[];loads=0;tools=Counter();first_edit=None
        for e in records:
            v=e['Payload']
            if isinstance(v,str):
                try:v=json.loads(v)
                except json.JSONDecodeError:continue
            if e['Kind']=='ModelResponse':
                round_number+=1
                expected=policy.format(round_number,max(0,12-round_number),source,str(source!=initial_source),str(last_pass==source),verify_calls)
                assert read(requests[round_number-1])['Messages'][-1]['Text']==expected,'Actual reminder mismatch'
                for call in v['calls']:
                    tools[call['tool']]+=1
                    if first_edit is None and call['tool'] in ['apply_edits','replace_lines','replace_text']:first_edit=round_number
            if e['Kind']!='ToolCallCompleted':continue
            content=json.loads(v['content']) if v.get('content') else {}
            assert 'compilation' not in content,'Unexpected precommit compilation'
            if content.get('written') and v['tool'] in ['apply_edits','replace_text','replace_lines']:source=content['sourceHash']
            if v['tool']=='build' and v['outcome']=='Succeeded' and not content.get('error'):build_executions+=1
            if v['tool']=='skill' and content.get('content')==rendered:loads+=1
            if v['outcome']!='Succeeded' or content.get('error'):
                tool_errors.append({'Round':round_number,'Tool':v['tool'],'Error':content.get('error') or v['outcome'],'Diagnostic':v.get('diagnostic')})
            if v['tool']=='verify_examples':
                if v['outcome']=='Succeeded':verify_calls+=1
                checks=content.get('Checks',[])
                if checks:
                    verify_executions+=1
                    assert content['SourceHash']==source
                    if all(c['Passed'] for c in checks):last_pass=source
                verifications.append({'Round':round_number,'SourceHash':content.get('SourceHash'),'StartingSource':content.get('SourceHash')==tasks[trial['Task']]['TargetBefore']['Sha256'],'Passed':sum(c['Passed'] for c in checks),'Total':len(checks),'BehaviorChecks':sum(c['Name'] in tasks[trial['Task']]['Cases']['public'] and c.get('Actual')!='split-time-budget-exhausted' for c in checks),'Failures':[c['Name'] for c in checks if not c['Passed']]})
        assert round_number==len(requests) if scored else round_number<=len(requests)
        for pending in requests[round_number:]:
            n=int(pending.stem.split('-')[-1]);assert read(pending)['Messages'][-1]['Text']==policy.format(n,max(0,12-n),source,str(source!=initial_source),str(last_pass==source),verify_calls)
        assert build_executions<=2 and verify_executions<=2 and build_executions+verify_executions<=4
        assert source==result['SourceHash']==sub['SourceHash'] and result['PublicPassForFinalSource']==(last_pass==source)
        patterns=set()
        if scored:
            assert loads and sub['SkillLoaded'] and result['SkillLoaded'] and sub['Outcome']=='Submitted' and result['SubmissionDecision']['Accepted']
            receipt=read(path/'handoff/receipt.json');source=(path/'handoff/source.cs').read_bytes()
            assert sha(source)==receipt['SourceHash']==sub['SourceHash']==result['SourceHash']
            assert (path/'sealed-submission'/target).read_bytes()==source
            assert sha((path/'sealed-submission/Driver.cs').read_bytes())==tasks[trial['Task']]['DriverSha256']
            final=[e for e in records if e['Kind']=='ModelResponse'][-1]['Payload']['calls']
            assert len(final)==1 and final[0]['tool']=='submit_source' and final[0]['id']==receipt['InvocationId'] and final[0]['arguments']['source_hash']==receipt['SourceHash']
            timeline=[json.loads(l) for l in (path/'repair/timeline.jsonl').read_text().splitlines()]
            assert all(e['At']<=receipt['CreatedAt'] for e in timeline if e['Stage']=='model-start')
            for check in result['Checks']:
                if not check['Passed']:
                    if check['Name']=='build':patterns.update('build:'+c for c in set(re.findall(r'error (CS\d+):',check['Actual'])) or {'unknown'})
                    else:patterns.add('case:'+check['Name'])
            category='passed' if trial['Status']=='passed' else 'submitted-compilation-failure' if any(p.startswith('build:') for p in patterns) else 'submitted-execution-or-output-failure' if any(p in patterns for p in ['case:execution','case:output-contract']) else 'submitted-behavior-failure'
        else:
            assert not result['Checks'] and not (path/'sealed-submission').exists()
            category='unsubmitted-round-budget' if sub['Outcome']=='ToolRoundLimitReached' else 'unsubmitted-time-budget' if sub.get('ElapsedSeconds',0)>=175 else 'unsubmitted-protocol-completion' if sub['Outcome']=='Completed' else 'unsubmitted-provider-or-runtime-failure'
        row.update(BuildExecutions=build_executions,VerificationExecutions=verify_executions,BehaviorFeedback=any(v['BehaviorChecks'] for v in verifications),Category=category,FailurePatterns=sorted(patterns),Requests=len(requests),Seconds=sub['ElapsedSeconds'],SkillLoads=loads,FirstEditRound=first_edit,Tools=dict(tools),ToolErrors=tool_errors,Verifications=verifications,FinalHashVerified=bool(verifications) and verifications[-1]['SourceHash']==result['SourceHash'],PublicPassForFinalSource=result['PublicPassForFinalSource'],Transport=transport)
        rows.append(row)
    summaries=[]
    for task in tasks:
        selected=[t for t in rows if t['Task']==task];patterns=defaultdict(list)
        for t in selected:
            for pattern in t['FailurePatterns']:patterns[pattern].append(t['Repeat'])
        summaries.append({'Task':task,'Family':tasks[task]['Family'],'Attempted':len(selected),'Scored':sum(t['Scored'] for t in selected),'Passed':sum(t['Status']=='passed' for t in selected),'Categories':dict(Counter(t['Category'] for t in selected)),'FailurePatterns':dict(patterns),'RepeatedScoredFailurePatterns':{k:v for k,v in patterns.items() if len(v)>=2},'ObservedToolErrors':dict(Counter(e['Error'] for t in selected for e in t['ToolErrors']))})
    for row in rows:
        if row["Category"]!="adapter-infrastructure-failure":row["DiagnosticReplay"]=replay(directory,row)
    arms=[]
    for arm in ['baseline','candidate']:
        selected=[t for t in rows if t['Arm']==arm]
        arms.append({'Arm':arm,'Attempted':len(selected),'Scored':sum(t['Scored'] for t in selected),'Passed':sum(t['Status']=='passed' for t in selected),'Unscored':sum(not t['Scored'] for t in selected),'BehaviorFeedbackTrials':sum(t['BehaviorFeedback'] for t in selected),'Requests':sum(t['Requests'] for t in selected),'Seconds':sum(t['Seconds'] or 0 for t in selected)})
    pairs=[]
    for task in tasks:
        for n in [1,2]:
            a,b=[next(t for t in rows if t['Task']==task and t['Repeat']==n and t['Arm']==arm) for arm in ['baseline','candidate']];eligible=a['Scored'] and b['Scored']
            pairs.append({'Task':task,'Repeat':n,'Eligible':eligible,'Improved':eligible and a['Status']=='task-failed' and b['Status']=='passed','Regressed':eligible and a['Status']=='passed' and b['Status']=='task-failed'})
    adopt=all(t['Scored'] for t in rows) and arms[1]['Passed']>arms[0]['Passed'] and any(p['Improved'] for p in pairs) and not any(p['Regressed'] for p in pairs)
    return {'Arms':arms,'Pairs':pairs,'MeetsPredeclaredAdoptionRule':adopt,'Schema':'frozen-transfer-analysis.v1','ConfigurationMatches':True,'OnlyFrozenSkillDiffers':True,'ReservedModelIdentifiersAbsent':True,'SubmittedReceiptsMatch':True,'InputHashes':input_hashes,'HttpStatuses':dict(http),'Categories':dict(Counter(t['Category'] for t in rows)),'Attempted':len(rows),'Scored':sum(t['Scored'] for t in rows),'Unscored':sum(not t['Scored'] for t in rows),'Passed':sum(t['Status']=='passed' for t in rows),'TaskSummaries':summaries,'Trials':rows,'Conclusion':'Frozen-candidate paired transfer on expanded development fixture; no direct pooling with previous scores. Compilation and behavior failures are distinct; unsubmitted attempts unscored. Observed tool mistakes are not causal proof. Four consumed expanded development tasks, three families; frozen candidate predates transfer observations. Only Skill differs; no untouched-test, statistical generalization or activation claim. No candidate generation, reserved evaluation or final-holdout model run.'}

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('directory',type=Path);args=parser.parse_args();result=analyze(args.directory)
    (args.directory/'baseline-analysis.json').write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n')
    print(json.dumps({k:result[k] for k in ['Arms','Pairs','MeetsPredeclaredAdoptionRule','Categories','HttpStatuses']},ensure_ascii=False,indent=2))
