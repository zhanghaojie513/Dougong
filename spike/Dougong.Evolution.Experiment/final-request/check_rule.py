"""Truth-table checks of decision logic; synthetic data is not repair evidence."""
from analyze import adoption_rule
rows=[{'Scored':True} for _ in range(4)]
pair=lambda improved=False,regressed=False:{'Eligible':True,'Improved':improved,'Regressed':regressed}
assert adoption_rule(rows,[pair(True),pair()])
assert not adoption_rule(rows,[pair(),pair()])
assert not adoption_rule(rows,[pair(True),pair(regressed=True)])
assert not adoption_rule([{'Scored':False}]+rows[1:],[pair(True),pair()])
assert not adoption_rule(rows[:3],[pair(True),pair()])
print('FINAL REQUEST RULE: 5/5 synthetic truth-table checks; no provider calls')

if __name__=="__main__":
    import sys,json
    from pathlib import Path
    if len(sys.argv)>1:(Path(sys.argv[1])/"rule-checks.json").write_text(json.dumps({"SyntheticOnly":True,"Passed":5,"Total":5,"DoesNotRepresentModelPerformance":True},indent=2)+"\n")
