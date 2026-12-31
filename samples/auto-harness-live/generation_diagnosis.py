"""Matched interventions over a shared, fixed proposal pool; no inferred intent."""
from collections import Counter

def passed(option):
    return bool(option['bits']) and all(option['bits'])

def explain(row,choice):
    options=row['options']
    available=[i for i,o in enumerate(options) if passed(o)]
    if not options or choice<0:
        label='no_submission'
    elif choice>=len(options):
        raise ValueError('Unknown option')
    elif passed(options[choice]):
        label='passed'
    elif available:
        label='selection_miss'
    elif all(o['bits'] is None for o in options):
        label='no_completed_execution'
    else:
        label='no_verified_candidate'
    interventions=[]
    for i,o in enumerate(options):
        if o['features']['Form']!='drop':continue
        full,=[j for j,c in enumerate(options) if c['features']['Form']=='original' and c['origin']==o['origin']]
        effect=o.get('effect')
        if effect is None:
            result='unknown'
        elif min(effect)<0 and max(effect)>0:
            result='mixed'
        elif min(effect)<0:
            result='harm'
        elif max(effect)>0:
            result='improvement'
        else:
            result='unchanged'
        interventions.append(dict(full=full,without=i,removed=o['removed'],result=result))
    return dict(repo=row['repo'],repeat=row['repeat'],chosen=choice,label=label,verified=available,
                interventions=interventions)

def diagnose(report):
    rows=report['trials']
    held=rows[12:]
    output={}
    for arm in report['rounds'][0]:
        indices=[i for group in report['rounds'] for i in group[arm]['choices']]
        traces=[explain(r,i) for r,i in zip(held,indices,strict=True)]
        output[arm]=dict(summary=dict(Counter(t['label'] for t in traces)),traces=traces)
    counts=Counter(item['result'] for row in rows for item in explain(row,0)['interventions'])
    switches=[]
    for plan in report['plans'][1:]:
        parent=plan['candidates'][0]
        for i,(a,b) in enumerate(zip(parent['marks'],plan['winner']['marks'],strict=True)):
            if a!=b:
                switches.append(dict(generation=plan['generation'],repo=rows[i]['repo'],before=a,after=b,
                    previous=parent['choices'][i],selected=plan['winner']['choices'][i]))
    return dict(removals=dict(counts),developmentChanges=switches,held=output)
