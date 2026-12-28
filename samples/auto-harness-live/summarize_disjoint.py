"""Post-hoc sensitivity analysis only. Never authorize holdout evaluation."""
import json
from pathlib import Path
from audit_cohort_history import audit
from score_ablation import read, summarize, arms

def screened(original, supplement, overlaps):
    old={row['id']:row for row in original['rows']}
    fresh={row['id']:row for row in supplement['rows']}
    if len(old)!=10 or set(fresh)!=set(overlaps) or len(fresh)!=len(supplement['rows']):
        raise ValueError('Replacement slots must equal the entire overlap set')
    if {r['fix'] for r in old.values()} & {r['fix'] for r in fresh.values()}:
        raise ValueError('Previously dispatched fix')
    if original['model']!=supplement['model']:
        raise ValueError('Model drift')
    records=[*old.values(),*fresh.values()]
    seen={r[arm]['dispatch'] for r in records for arm in arms.values()}
    if len(seen)!=len(records)*3:
        raise ValueError('Repeated or missing dispatch')
    rows=[fresh.get(k,r) for k,r in old.items()]
    if len({row['fix'] for row in rows})!=len(rows):
        raise ValueError('Duplicate cohort fix')
    stats=summarize(rows)
    for pair in stats['comparisons'].values():
        pair.pop('eligible',None)
    stats.update(model=original['model'],promotionAllowed=False,analysis='post-hoc',
                 priorStudies=overlaps,originalSeal=original['seal'],supplementSeal=supplement['seal'])
    return stats

if __name__=='__main__':
    folder=Path('docs/auto-harness-history/study-34')
    result=screened(read(folder/'results.json'),read(folder/'supplement.json'),
                    audit(Path('artifacts/upstream/study-34')))
    print(json.dumps(result,indent=2))
