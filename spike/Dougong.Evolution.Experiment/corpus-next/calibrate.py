"""Before-model host calibration of the new scoped historical fixtures."""
from pathlib import Path
import importlib.util,json,hashlib,subprocess,sys
root=Path(__file__).resolve().parents[3];base=Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('controls',base.parent/'corpus/check_corpus.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);m.CORPUS=base
catalog=json.loads((base/'catalog.draft.json').read_text())
expected={
'manifest-snapshot':(['dependency-list-snapshot','null-collections','version-validation'],['service-array-snapshot','contract-list-snapshot','exposed-dependencies-readonly','factory-service-snapshot'],['dependency-list-snapshot'],['service-array-snapshot','contract-list-snapshot','exposed-dependencies-readonly','factory-service-snapshot']),
'workspace-gates':(['cross-instance-same-workspace','different-workspace-independent','cancelled-wait-releases'],['normalized-cross-instance','mixed-serial-exclusive','same-instance-path-alias','dispose-peer-keeps-shared-gate','shared-bookkeeping-reclaimed'],['cross-instance-same-workspace'],['normalized-cross-instance','mixed-serial-exclusive','same-instance-path-alias']),
'resource-base':(['relative-read-key','absolute-write-key','legacy-normalization'],['relative-write-key','updated-session-base','relative-absolute-alias','dependencies-and-permissions'],['relative-read-key'],['relative-write-key','updated-session-base','relative-absolute-alias']),
 'terminal-margin':(['long-ascii-margin','short-ascii','redirected-plain'],['minimal-two-column-margin','wide-character-margin','mixed-width-margin','already-fitting-text'],['long-ascii-margin'],['minimal-two-column-margin','wide-character-margin','mixed-width-margin']),
'plan-readonly':(['result-query-allowed','read-tool-allowed','write-tool-blocked'],['workspace-query-allowed','existing-memory-queries','unknown-and-execution-blocked','mode-transitions'],['result-query-allowed'],['workspace-query-allowed']),
'stream-sentinels':(['empty-continuation-identity','ordinary-omitted-identity','ordinary-stream-fallback'],['empty-nonfinal-finish','combined-sentinels','multiple-indices','sentinels-end-fallback'],['empty-continuation-identity'],['empty-nonfinal-finish','combined-sentinels','multiple-indices','sentinels-end-fallback'])}
for t in catalog['Tasks']:
 pub,acc,pfail,afail=expected[t['Id']];t['Cases']={'public':pub,'acceptance':acc};t['ExpectedBeforeFailures']={'public':pfail,'acceptance':afail};t['DriverSha256']=m.digest((base/t['Driver']).read_bytes())
(base/'catalog.draft.json').write_text(json.dumps(catalog,ensure_ascii=False,indent=2)+'\n')
from datetime import datetime,timezone
output=root/('artifacts/evolution/'+datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')+'-next-fixture-calibration');output.mkdir(exist_ok=True)
results=[]
for t in catalog['Tasks']:
 try:results.append(m.check_task(t,output,1))
 except Exception as e:print(t['Id'],'BUILD/CONTROL ERROR',type(e).__name__,str(e),flush=True);results.append({'Task':t['Id'],'Passed':False,'Error':str(e)})
(output/'report.json').write_text(json.dumps(results,ensure_ascii=False,indent=2)+'\n')
print('Passed',sum(r['Passed'] for r in results),'/',len(results))
sys.exit(0 if all(r['Passed'] for r in results) else 2)
