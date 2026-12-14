"""Audit the explicitly incomplete network-failure campaign; never substitutes a score or missing usage."""
import json,hashlib
from pathlib import Path
root=Path(__file__).resolve().parents[3]; base=root/'artifacts/auto-harness-real/batch-v15'
def read(p):return json.loads(p.read_text())
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
claim=read(base/'batch-v15.claim.json'); batch=Path(claim['Directory']); plan=read(batch/'plan.json'); result=read(batch/'result.json')
assert sha(batch/'plan.json')==claim['PlanHash'] and result['Result']['Outcome']==7
controls=read(batch/'controls.json'); assert controls['Passed'] and len(controls['Controls'])==24 and len(controls['Tools'])==51
assert result['Active']['Revision']==1 and result['OldSessionPinned']
reported=partial_input=requests=incomplete=0
for f in list((batch/'optimizer').rglob('transport-*.json'))+list((batch/'trials').glob('*/repair/transport-*.json')):
 d=read(f); requests+=1; u=d['UsageSnapshots'][-1] if d['UsageSnapshots'] else {}
 if d['HasTerminalSignal']:
  assert d['HttpStatus']==200 and 'input_tokens' in u and 'output_tokens' in u
  reported+=sum(u.get(k,0) for k in ('input_tokens','output_tokens','cache_read_input_tokens','cache_creation_input_tokens'))
 else:
  incomplete+=1; assert d['End']=='read-error' and d['ErrorType']=='HttpIOException'
  partial_input+=sum(u.get(k,0) for k in ('input_tokens','cache_read_input_tokens','cache_creation_input_tokens'))
assert incomplete==1
trials=[]
for t in (batch/'trials').iterdir():
 h=read(t/'host-result.json')['Result']; q=read(t/'request.json')
 trials.append({'Task':q['TaskId'],'Completed':h['Completed'],'Passed':h['Passed'],'Tokens':h['Metrics']['Usage']['Tokens']})
assert len(trials)==7 and sum(t['Completed'] for t in trials)==6
assert len([t for t in trials if t['Task']=='resource-base' and not t['Completed']])==1
assert not (root/'artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json').exists()
print(json.dumps({'Batch':str(batch),'Outcome':'BudgetExceeded','EligibleForEfficacy':False,'ActualTaskExecutions':7,'CompleteTaskExecutions':6,'PhysicalRequests':requests,
 'SdkKnownTokens':result['Result']['KnownTokens'],'ExactReportedTokensOnTerminalRequests':reported,'IncompleteRequests':incomplete,'PartiallyReportedInputAndCache':partial_input,
 'ExactCampaignUsageKnown':False,'UnknownOutputNeverRecordedAsZero':True,'ReservedValidationUnused':True,'ActiveRevision':1,'Trials':trials},indent=2))
