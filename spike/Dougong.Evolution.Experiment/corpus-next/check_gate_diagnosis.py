"""Check the bounded diagnostic observations without rerunning a provider or changing scores."""
import argparse,hashlib,json
from pathlib import Path

def check(output,batch):
    d=json.loads((output/'report.json').read_text());rows={r['Name']:r for r in d['Rows']}
    checks=[]
    def require(name,ok):
        assert ok,name
        checks.append({'Name':name,'Passed':True})
    require('six-exact-source-inputs',len(rows)==6 and all(hashlib.sha256((output/name/'ToolResourceGate.cs').read_bytes()).hexdigest().upper()==r['SourceHash'] for name,r in rows.items()))
    require('diagnostic-driver-hash',hashlib.sha256((output/'diagnostic-driver.cs.txt').read_bytes()).hexdigest().upper()==d['DriverHash'])
    before=rows['historical-before']['Probes'];fixed=rows['historical-fixed']['Probes']
    require('historical-shared-alias-controls',not before['shared']['BlockedBeforeRelease'] and not before['alias']['BlockedBeforeRelease'] and fixed['shared']['BlockedBeforeRelease'] and fixed['alias']['BlockedBeforeRelease'])
    current=rows['repeat-1-current']['Probes']
    require('current-shares-but-misses-alias',current['shared']['BlockedBeforeRelease'] and not current['alias']['BlockedBeforeRelease'])
    require('current-dispose-leaves-seven-entries',current['bookkeeping']['AfterReleaseStatic']==8 and current['bookkeeping']['AfterDisposeStatic']==7 and fixed['bookkeeping']['AfterDisposeStatic']==0)
    for n in [1,2]:
        p=rows[f'repeat-{n}-precommit-build']['Probes']
        require(f'precommit-{n}-instance-table-not-shared',not p['shared']['BlockedBeforeRelease'] and not p['alias']['BlockedBeforeRelease'] and p['bookkeeping']['AfterReleaseStatic']==0 and p['bookkeeping']['AfterReleaseInstance']==8)
    require('serial-release-ownership-counterexample',rows['repeat-1-precommit-build']['Probes']['serial-ownership']['UnrelatedExclusiveReleasedSerial'] and not fixed['serial-ownership']['UnrelatedExclusiveReleasedSerial'])
    require('uncompilable-submission-not-behavior-scored',rows['repeat-2-current']['BuildExitCode']!=0 and not rows['repeat-2-current']['Probes'])
    frozen=json.loads((batch/'structural-tools-analysis.json').read_text())['InputHashes']
    require('frozen-report-and-sessions-unchanged',all(hashlib.sha256((batch/k if k=='report.json' else Path(k)).read_bytes()).hexdigest().upper()==v for k,v in frozen.items()))
    require('posthoc-development-only',d['PosthocDevelopmentOnly'] and d['OriginalScoresUnchanged'] and d['ProviderCalls']==0)
    (output/'checks.json').write_text(json.dumps(checks,indent=2)+'\n')
    print(f'GATE DIAGNOSIS CHECKS: {len(checks)}/{len(checks)}')
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('output',type=Path);p.add_argument('batch',type=Path);a=p.parse_args();check(a.output,a.batch)
