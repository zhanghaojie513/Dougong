from unittest import TestCase
from score_ablation import summarize

def fixture():
    return [dict(cold=dict(bits=[i>=3,True],tokens=100,seconds=10,prompt='cold'),
                 summary=dict(bits=[True,True],tokens=125,seconds=15,prompt='summary'),
                 strategy=dict(bits=[True,True],tokens=125,seconds=15,prompt='strategy')) for i in range(10)]

class AblationTests(TestCase):
    def test_gates_are_independent_and_inclusive(self):
        results=summarize(fixture())['comparisons']
        self.assertTrue(results['strategy-vs-cold']['eligible'])
        self.assertTrue(results['summary-vs-cold']['eligible'])
        self.assertFalse(results['strategy-vs-summary']['eligible'])

    def test_no_credit_when_baseline_missing(self):
        rows=fixture()
        del rows[0]['cold']['bits']
        score=summarize(rows)['comparisons']['summary-vs-cold']
        self.assertFalse(score['eligible'])
        self.assertEqual(2,score['scored']['wins'])
        self.assertEqual(9,score['changedPrompt']['n'])

    def test_identical_prompts_do_not_establish_transfer(self):
        rows=fixture()
        rows[0]['summary']['prompt']='cold'
        rows[1]['summary']['bits']=[True,False]
        score=summarize(rows)['comparisons']['summary-vs-cold']
        self.assertEqual(1,score['changedPrompt']['wins'])
        self.assertEqual(1,score['scored']['regressions'])
        self.assertFalse(score['eligible'])

    def test_overrun_or_missing_usage_blocks_eligibility(self):
        for field,value in [('seconds',15.01),('tokens',126),('tokens',None)]:
            rows=fixture()
            if value is None:
                del rows[0]['strategy'][field]
            else:
                rows[0]['strategy'][field]=value
            self.assertFalse(summarize(rows)['comparisons']['strategy-vs-cold']['eligible'])

    def test_experience_funnel_tracks_four_separated_rates(self):
        rows=fixture()
        rows[0]['strategy'].update(candidateHit=True,summaryExposed=True,strategyGenerated=True,strategyOperation=True,exact=True)
        rows[1]['strategy'].update(candidateHit=True,summaryExposed=True,strategyGenerated=True,strategyOperation=False,exact=False)
        rows[2]['strategy'].update(candidateHit=True,summaryExposed=False,strategyGenerated=False,strategyOperation=False,exact=False)
        funnel=summarize(rows)['experienceFunnel']['strategy']
        self.assertEqual((3,2,2,1,1),(funnel['candidateHits'],funnel['summaryExposed'],funnel['strategyGenerated'],funnel['strategyOpAdopted'],funnel['strategyExactAdopted']))
        self.assertAlmostEqual(0.3,funnel['candidateHitRate'])
        self.assertAlmostEqual(0.2,funnel['summaryExposedRate'])
        self.assertAlmostEqual(0.2,funnel['strategyGeneratedRate'])
        self.assertAlmostEqual(0.5,funnel['strategyAdoptionRate'])


class DisjointAuditTests(TestCase):
    def test_history_audit_detects_earlier_source_commits(self):
        import json
        from pathlib import Path
        from tempfile import TemporaryDirectory
        from audit_cohort_history import audit
        with TemporaryDirectory() as directory:
            folder=Path(directory)/'study-34'
            folder.mkdir()
            (folder/'reference.json').write_text(json.dumps({
                'issue-1':{'groups':[{'repo':'Python','fix':'5386e4900b83a7f26a46507f20a46b6c9bf25f77'}]},
                'issue-2':{'groups':[{'repo':'keon','fix':'0000000000000000000000000000000000000000'}]},
            }))
            self.assertEqual({'issue-1':[1]},audit(folder))

    def test_screened_post_hoc_analysis_forbids_promotion_and_duplicate_dispatch(self):
        from summarize_disjoint import screened
        def mk_rows(ids, prefix):
            out=[]
            for i,k in enumerate(ids):
                row=dict(id=k,fix=f'{prefix}-{k}')
                for arm in ('cold','summary','strategy'):
                    row[arm]=dict(bits=[True,True],tokens=100,seconds=10,prompt=arm,dispatch=f'{prefix}-{k}-{arm}')
                out.append(row)
            return out
        original=dict(model='glm-5.3-flash',seal='s1',rows=mk_rows([f'issue-{i}' for i in range(1,11)],'orig'))
        supplement=dict(model='glm-5.3-flash',seal='s2',rows=mk_rows(['issue-1','issue-2'],'sup'))
        result=screened(original,supplement,{'issue-1':[1],'issue-2':[13]})
        self.assertFalse(result['promotionAllowed'])
        self.assertEqual('post-hoc',result['analysis'])
        for pair in result['comparisons'].values():
            self.assertNotIn('eligible',pair)
        supplement['rows'][0]['cold']['dispatch']=original['rows'][2]['cold']['dispatch']
        with self.assertRaises(ValueError):
            screened(original,supplement,{'issue-1':[1],'issue-2':[13]})

    def test_verify_upstream_sources_blocks_historical_case_overlap(self):
        import hashlib, json, subprocess
        from pathlib import Path
        from tempfile import TemporaryDirectory
        import verify_upstream_sources
        with TemporaryDirectory() as directory:
            root=Path(directory)
            repo=root/'Python'
            repo.mkdir()
            for cmd in (['init','-q'],['config','user.email','t@e.invalid'],['config','user.name','T']):
                subprocess.check_call(['git','-C',str(repo),*cmd])
            (repo/'a.py').write_text('x=1\n')
            subprocess.check_call(['git','-C',str(repo),'add','.'])
            subprocess.check_call(['git','-C',str(repo),'-c','commit.gpgsign=false','commit','-qm','base'])
            base=subprocess.check_output(['git','-C',str(repo),'rev-parse','HEAD'],text=True).strip()
            (repo/'a.py').write_text('x=2\n')
            subprocess.check_call(['git','-C',str(repo),'add','.'])
            subprocess.check_call(['git','-C',str(repo),'-c','commit.gpgsign=false','commit','-qm','fix'])
            fix=subprocess.check_output(['git','-C',str(repo),'rev-parse','HEAD'],text=True).strip()
            # Wrapper repo containing Python/ tree at BaseCommit
            wrap=root/'wrap'
            wrap.mkdir()
            for cmd in (['init','-q'],['config','user.email','t@e.invalid'],['config','user.name','T']):
                subprocess.check_call(['git','-C',str(wrap),*cmd])
            (wrap/'Python').mkdir()
            (wrap/'Python/a.py').write_text('x=1\n')
            subprocess.check_call(['git','-C',str(wrap),'add','.'])
            subprocess.check_call(['git','-C',str(wrap),'-c','commit.gpgsign=false','commit','-qm','wrap'])
            wrap_base=subprocess.check_output(['git','-C',str(wrap),'rev-parse','HEAD'],text=True).strip()
            study=root/'study-35'
            study.mkdir()
            batch={'Experience':[],'Tasks':[{'Id':'issue-1','Locations':{},'Upstream':True,'SymptomOnly':True,
                'Plan':{'Repository':str(wrap),'BaseCommit':wrap_base,'AllowedFiles':[]}}]}
            ref={'issue-1':{'groups':[{'repo':'Python','base':base,'fix':fix,'path':'Python/a.py',
                'before':[False],'after':[True],'bits':[False]}]}}
            (study/'batch.json').write_text(json.dumps(batch))
            (study/'training.json').write_text('[]')
            (study/'reference.json').write_text(json.dumps(ref))
            seal={str(study/n):hashlib.sha256((study/n).read_bytes()).hexdigest()
                  for n in ('batch.json','training.json','reference.json')}
            (study/'seal.json').write_text(json.dumps(seal))
            # Patch audit_cohort_history.audit to simulate a historical overlap
            from unittest.mock import patch
            with patch('audit_cohort_history.audit',return_value={'issue-1':[1]}):
                with self.assertRaises(ValueError) as ctx:
                    verify_upstream_sources.verify(study)
                self.assertIn('historical cases',str(ctx.exception))
            with patch('audit_cohort_history.audit',return_value={}):
                verify_upstream_sources.verify(study)
