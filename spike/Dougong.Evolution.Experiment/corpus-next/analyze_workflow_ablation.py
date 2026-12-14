"""Audit reminder-only AB/BA comparison; preserve unscored attempts and fixed budgets."""
import argparse
from collections import Counter
import copy
import hashlib
import json
from pathlib import Path
import re

def read(path):return json.loads(path.read_text())
def sha(value):return hashlib.sha256(value.encode() if isinstance(value,str) else value).hexdigest().upper()
def canonical(value):return json.dumps(value,sort_keys=True,ensure_ascii=False)

def analyze(batch):
    m=read(batch/'manifest.json');report=read(batch/'report.json');catalog=read(batch/'catalog.json')
    assert m['Schema']=='workflow-ablation-manifest.v1' and report['Schema']=='workflow-ablation-report.v1'
    assert m['Split']==report['Split']=='development' and m['Repeats']==report['Repeats']==2
    assert report['Complete'] and len(report['Trials'])==report['ExpectedTrials']==m['ExpectedTrials']==8
    assert read(batch/'controls.json')['Passed'] and all(c['Passed'] for c in read(batch/'tool-checks.json'))
    assert sha((batch/'catalog.json').read_bytes())==m['CatalogSha256']=='04EF70826E743F7CC80A5F3E7FFFA1E180BAF77A7DA05388BE02B581462C90B6'
    tasks={t['Id']:t for t in m['Tasks']};assert set(tasks)=={'workspace-gates','resource-base'}
    assert all(t['Split']=='development' and t['Family']=='file-coordination' for t in tasks.values())
    for task in tasks.values():assert task==next(t for t in catalog['Tasks'] if t['Id']==task['Id'])
    rows=report['Trials'];order=[(task,n,arm) for task in tasks for n in [1,2] for arm in (['current','compile-first'] if n==1 else ['compile-first','current'])]
    assert [(t['Task'],t['Repeat'],t['Arm']) for t in rows]==order
    skill=(batch/'baseline.SKILL.md').read_text();assert sha(skill)==m['SkillHash']=='2F9C18A83DD2E4C0DE3F0A33BEDD831C6BE8D8CC01B104B56CB56DCEBA64F004'
    desc=next(l.removeprefix('description: ') for l in skill.splitlines() if l.startswith('description: '));body=skill[skill.index('\n---',3)+4:].rstrip()
    rendered='<skill_content name="repository-repair">\n'+desc+'\n\n'+body+'\n</skill_content>'
    policies={arm:(batch/(arm+'-policy.txt')).read_text() for arm in ['current','compile-first']}
    for arm,key in [('current','CurrentWorkflowHash'),('compile-first','CompileFirstWorkflowHash')]:assert sha(policies[arm])==m[key]
    control_advice='verify_examples already builds. Fix actual diagnostics; syntax validity or build success is not behavioral success.'
    advice='After editing, prefer the existing independent build tool first while its original two-call budget permits. Correct reported compiler diagnostics and use remaining build slots before spending verify_examples. Once compilation is clean (or independent build slots are exhausted), run verify_examples for behavioral feedback. Build success is not behavioral success. Reserve a request for explicit submission and respect all existing limits.'
    assert policies['current'].count(control_advice)==1 and policies['current'].replace(control_advice,advice)==policies['compile-first']
    for field,name in [('RunnerHash','Dougong.Evolution.Experiment.dll'),('AgentHash','Dougong.Agent.dll'),('AiHash','Dougong.Ai.dll'),('SyntaxParserHash','Microsoft.CodeAnalysis.CSharp.dll'),('SyntaxCoreHash','Microsoft.CodeAnalysis.dll')]:assert sha((batch/'runner-snapshot'/name).read_bytes())==m[field],field
    old=read(batch/'prior-catalog.json');reserved=[t for t in catalog['Tasks'] if t['Split']!='development']+[t for t in old['Tasks'] if t['Split']=='final-holdout']
    markers=[t['Id'] for t in reserved]+[Path(t['TargetBefore']['Path']).name for t in reserved]+[c for t in reserved for cases in t['Cases'].values() for c in cases if '-' in c]
    profile=None;initial={};http=Counter();input_hashes={'report.json':sha((batch/'report.json').read_bytes())}
    for row in rows:
        path=Path(row['Directory']);arm=row['Arm'];scored=row['Status'] in ['passed','task-failed'];row['Scored']=scored
        if row['Status']=='adapter-infrastructure-failed':
            row.update(BehaviorFeedback=False,FinalHashVerified=False,PublicPassForFinalSource=False,Requests=0,Seconds=0,ToolErrors=[],Verifications=[],BuildExecutions=0,BuildCompilerFailures=0,VerificationCompilerFailures=0,CompileAttempts=0);continue
        p=read(path/'model-profile.json');assert p.pop('WorkflowCondition')==arm
        assert p.pop('WorkflowPolicyHash')==sha(policies[arm]);assert p.pop('WorkflowVersion')==('budget-reminder.submit.v1' if arm=='current' else 'budget-reminder.compile-first.v1')
        if profile is None:profile=p
        assert p==profile and p['SkillHash']==m['SkillHash'] and p['SystemHash']==m['SystemHash']
        assert p['Model']=='mimo-v2.6-flash' and p['ThinkingMode']=='disabled'
        for key in ['Seconds','Rounds','ModelCalls','PublicVerifications','SyntaxPolicy','EditPolicy','WireArgumentPolicy','SubmissionPolicy']:assert p[key]==m[key]
        tm=read(path/'task-manifest.json');assert tm['Task']==tasks[row['Task']] and tm['Arm']==arm and tm['Repeat']==row['Repeat']
        assert tm['SkillHash']==m['SkillHash'] and tm['WorkflowPolicyHash']==sha(policies[arm])
        assert (path/'repair/skills/repository-repair/SKILL.md').read_text()==skill
        requests=sorted((path/'repair').glob('request-*.json'));sub=read(path/'submission.json');result=read(path/'report.json')
        assert len(requests)==len(sub['Usage'])<=12 and sub['Outcome']==row['Outcome'] and result['Status']==row['Status']
        if requests:
            first=copy.deepcopy(read(requests[0]));assert sha(first['Messages'][0]['Text'])==m['SystemHash'] and sha(first['Messages'][1]['Text'])==tm['ContractHash']
            first['Messages'][-1]['Text']='<reminder-only-condition>'
            assert initial.setdefault(row['Task'],canonical(first))==canonical(first),'Initial request changed beyond the reminder'
        for file in requests:
            text=canonical(read(file));assert not any(marker in text for marker in markers),'Reserved identifier in request';assert not re.search(r'tp-[a-z0-9]{35,}',text)
        traces=sorted((path/'repair').glob('transport-*.json'))
        for file in traces:
            t=read(file);http[str(t.get('HttpStatus'))]+=1
            assert t.get('SentThinkingType') in [None,'disabled'] and t.get('RequestedMaxTokens') in [None,8192]
        records=[json.loads(l) for l in (path/'repair/session.jsonl').read_text().splitlines() if l and not l.startswith('#')]
        input_hashes[str(path/'repair/session.jsonl')]=sha((path/'repair/session.jsonl').read_bytes())
        source=tasks[row['Task']]['TargetBefore']['Sha256'];initial_hash=source;last_pass=None;round_number=0;verifications=[];builds=[];tool_errors=[];loads=0;verify_attempts=0;build_attempts=0;writes=[];seen={source:0};revisits=[]
        for e in records:
            v=e['Payload']
            if isinstance(v,str):
                try:v=json.loads(v)
                except json.JSONDecodeError:continue
            if e['Kind']=='ModelResponse':
                round_number+=1;request=read(path/'repair'/f'request-{round_number:02}.json');hint=request['Messages'][-1]['Text']
                expected=policies[arm].format(round_number,max(0,12-round_number),source,str(source!=initial_hash),str(last_pass==source),verify_attempts)
                assert hint==expected,'Actual reminder differs from frozen condition/state'
            if e['Kind']!='ToolCallCompleted':continue
            content=json.loads(v['content']) if v.get('content') else {};tool=v['tool']
            if tool=='skill' and content.get('content')==rendered:loads+=1
            if v['outcome']!='Succeeded' or content.get('error'):tool_errors.append({'Round':round_number,'Tool':tool,'Error':content.get('error') or v['outcome'],'Diagnostic':v.get('diagnostic')})
            if tool in ['apply_edits','replace_lines','replace_text'] and content.get('written'):
                source=content['sourceHash'];writes.append({'Round':round_number,'SourceHash':source})
                if source in seen:revisits.append({'Round':round_number,'MatchesRound':seen[source]})
                seen[source]=round_number
            if tool=='build' and v['outcome']=='Succeeded':
                build_attempts+=1
                if not content.get('error'):builds.append({'Round':round_number,'SourceHash':source,'Failed':content['ExitCode']!=0,'CompilerCodes':sorted(set(re.findall(r'error (CS\d+):',content.get('Output',''))))})
            if tool=='verify_examples' and v['outcome']=='Succeeded':
                verify_attempts+=1
                if not content.get('error'):
                    assert content['SourceHash']==source
                    checks=content['Checks'];passed=bool(checks) and all(c['Passed'] for c in checks)
                    if passed:last_pass=source
                    verifications.append({'Round':round_number,'SourceHash':source,'BehaviorChecks':sum(c['Name']!='build' for c in checks),'Passed':passed,'BuildFailed':any(c['Name']=='build' and not c['Passed'] for c in checks),'StartingSource':source==initial_hash})
        assert round_number==len(requests) if scored else round_number<=len(requests)
        assert len(builds)<=2 and len(verifications)<=2 and len(builds)+len(verifications)<=4
        assert source==sub['SourceHash']==result['SourceHash'] and result['PublicPassForFinalSource']==(last_pass==source)
        patterns=set()
        if scored:
            assert loads and sub['SkillLoaded'] and result['SkillLoaded'] and sub['Outcome']=='Submitted' and result['SubmissionDecision']['Accepted']
            receipt=read(path/'handoff/receipt.json');target=Path(tasks[row['Task']]['TargetBefore']['Path']).name
            assert sha((path/'handoff/source.cs').read_bytes())==source==receipt['SourceHash']
            assert (path/'sealed-submission'/target).read_bytes()==(path/'handoff/source.cs').read_bytes()
            assert sha((path/'sealed-submission/Driver.cs').read_bytes())==tasks[row['Task']]['DriverSha256']
            final=[e for e in records if e['Kind']=='ModelResponse'][-1]['Payload']['calls'];assert len(final)==1 and final[0]['tool']=='submit_source' and final[0]['id']==receipt['InvocationId']
            assert final[0]['arguments']['source_hash']==source
            timeline=[json.loads(l) for l in (path/'repair/timeline.jsonl').read_text().splitlines()];assert all(e['At']<=receipt['CreatedAt'] for e in timeline if e['Stage']=='model-start')
            for check in result['Checks']:
                if not check['Passed']:
                    if check['Name']=='build':patterns.update('build:'+c for c in set(re.findall(r'error (CS\d+):',check['Actual'])) or {'unknown'})
                    else:patterns.add('case:'+check['Name'])
        else:assert not result['Checks'] and not (path/'sealed-submission').exists()
        row.update(Requests=len(requests),Seconds=sub['ElapsedSeconds'],SkillLoads=loads,BehaviorFeedback=any(v['BehaviorChecks'] for v in verifications),BehaviorChecksObserved=sum(v['BehaviorChecks'] for v in verifications),BuildAttempts=build_attempts,BuildExecutions=len(builds),BuildCompilerFailures=sum(b['Failed'] for b in builds),VerificationCompilerFailures=sum(v['BuildFailed'] for v in verifications),CompileAttempts=len(builds)+len(verifications),ToolErrors=tool_errors,Verifications=verifications,Builds=builds,Writes=writes,RevisitedHashes=revisits,FinalHashVerified=any(v['SourceHash']==source for v in verifications),FinalHashPublicPassedRecord=any(v['SourceHash']==source and v['Passed'] for v in verifications),FailurePatterns=sorted(patterns))
    arms=[]
    for arm in ['current','compile-first']:
        selected=[t for t in rows if t['Arm']==arm]
        arms.append({'Arm':arm,'Attempted':4,'Scored':sum(t['Scored'] for t in selected),'Passed':sum(t['Status']=='passed' for t in selected),'Unscored':sum(not t['Scored'] for t in selected),'BehaviorFeedbackTrials':sum(t['BehaviorFeedback'] for t in selected),'Requests':sum(t['Requests'] for t in selected),'Seconds':sum(t['Seconds'] for t in selected),'IndependentBuilds':sum(t['BuildExecutions'] for t in selected),'VerificationCompilerFailures':sum(t['VerificationCompilerFailures'] for t in selected),'CompileAttempts':sum(t['CompileAttempts'] for t in selected),'FinalHashVerifiedTrials':sum(t['FinalHashVerified'] for t in selected),'PublicPassedForFinalSource':sum(t['PublicPassForFinalSource'] for t in selected),'ToolErrors':sum(len(t['ToolErrors']) for t in selected)})
    pairs=[]
    for task in tasks:
        for repeat in [1,2]:
            a,b=[next(t for t in rows if (t['Task'],t['Repeat'],t['Arm'])==(task,repeat,arm)) for arm in ['current','compile-first']];eligible=a['Scored'] and b['Scored']
            pairs.append({'Task':task,'Repeat':repeat,'Eligible':eligible,'Current':a['Status'],'CompileFirst':b['Status'],'Improved':eligible and a['Status']=='task-failed' and b['Status']=='passed','Regressed':eligible and a['Status']=='passed' and b['Status']=='task-failed','BehaviorFeedbackGained':not a['BehaviorFeedback'] and b['BehaviorFeedback'],'BehaviorFeedbackLost':a['BehaviorFeedback'] and not b['BehaviorFeedback']})
    improvements=sum(p['Improved'] for p in pairs);regressions=sum(p['Regressed'] for p in pairs)
    eligible=all(t['Scored'] for t in rows) and arms[1]['BehaviorFeedbackTrials']>arms[0]['BehaviorFeedbackTrials'] and improvements>0 and regressions==0
    return {'Schema':'workflow-ablation-analysis.v1','ConfigurationMatchesExceptReminder':True,'OnlyAdviceParagraphDiffers':True,'ActualAllRemindersMatchFrozenPolicies':True,'OriginalSkillOnly':True,'ReservedIdentifiersAbsent':True,'InputHashes':input_hashes,'HttpStatuses':dict(http),'Arms':arms,'Pairs':pairs,'Trials':rows,'EligiblePairs':sum(p['Eligible'] for p in pairs),'Improvements':improvements,'Regressions':regressions,'MeetsPredeclaredAdoptionRule':eligible,'Decision':'retain for further evaluation only' if eligible else 'retain current workflow; no demonstrated benefit under the fixed rule','Conclusion':'Exploratory development workflow comparison of two related tasks in one family. Not a Skill, budget, independent-family generalization, or activation claim.'}

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('batch',type=Path);args=parser.parse_args();result=analyze(args.batch)
    (args.batch/'workflow-ablation-analysis.json').write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n')
    print(json.dumps({k:result[k] for k in ['Arms','EligiblePairs','Improvements','Regressions','MeetsPredeclaredAdoptionRule','HttpStatuses']},ensure_ascii=False,indent=2))
