#!/usr/bin/env python3
from boundary_catalog import agent, files, terminal, writer

add, finish = writer("corpus-directed", {"Microsoft.Extensions.AI.Abstractions":"10.11.0"})

add('message-cost','ef43011',agent+'IContextCompactor.cs',files('ef43011',agent),
    'Correct TokenBudget.Estimate for mixed language histories. Charge one per Chinese ideograph (including Extension A and compatibility), kana, Hangul syllable, CJK punctuation and fullwidth character. Charge the remaining UTF-16 units together at four per token rounded up. Include 4 per message and 8 per tool call plus separate estimates of its ToolId and raw JSON arguments. Keep empty inputs and EffectiveInput behavior. Calls(n) uses n calls named read, each with empty object arguments, in a single empty assistant message.',
    '''string Cost(string text)=>TokenBudget.Estimate(text).ToString();
string Calls(int n)=>TokenBudget.Estimate(new[]{new AgentMessage(AgentRole.Assistant,""){ToolCalls=Enumerable.Range(0,n).Select(i=>new AgentToolCallRef(i.ToString(),"read",JsonSerializer.SerializeToElement(new{}))).ToArray()}}).ToString();''',
    [('ascii','Cost("abcdefgh")','2'),('chinese','Cost("你好")','2'),('overhead','Calls(0)','4'),('keep-empty','Cost("")','0')],
    [('call','Calls(1)','14'),('keep-mixed','Cost("a日b、cd")','3'),('wide','Cost("ＡＢカナ")','4')],
    [('extension','Cost("㐀㐁")','2'),('compatibility','Cost("豈更")','2'),('hangul','Cost("가나")','2'),('punctuation','Cost("。、「」")','4'),('calls','Calls(3)','34'),('keep-fraction','Cost("abcd字e字")','4')])
add('unknown-effects','42b71cf',agent+'SessionRecovery.cs',files('42b71cf',agent),
    'Replay interrupted tool invocations without executing them. Only a literal false mayHaveIrreversibleEffects on a started record makes an unknown outcome retryable. Preserve all Unknown entries, original arguments, sequence gaps and completed-call filtering. Expose RecoveredSession.Retryable as an ordered list of retryable UnknownOutcome entries. RequiresReconciliation and the blocking reason must consider only risky unknowns, identifying only their IDs, and sequence gaps must still block resumption. Inspect(mode) reports reconciliation, retryable IDs, and blocking IDs.',
    '''string Inspect(string mode){
    async Task<string> Read(){
      await using var store=await JsonlAgentStore.OpenAsync(Path.GetFullPath(Guid.NewGuid().ToString("N")+".jsonl"),"demo");
      int seq=0;
      foreach(var ch in mode){
        var id=ch+"call";
        var data=new Dictionary<string,object>{{"id",id},{"tool","operation"},{"arguments","{}"}};
        if(ch!='L')data["mayHaveIrreversibleEffects"]=ch=='S'?(object)"false":ch=='T';
        await store.CommitAsync(new(++seq,StoreRecordKind.ToolCallStarted,JsonSerializer.SerializeToElement(data)));
        if(ch=='D')await store.CommitAsync(new(++seq,StoreRecordKind.ToolCallCompleted,JsonSerializer.SerializeToElement(new{id,tool="operation",outcome="Succeeded"})));
      }
      var session=await SessionRecovery.ReplayAsync(store);
      var retry=typeof(RecoveredSession).GetProperty("Retryable")?.GetValue(session) as IEnumerable<UnknownOutcome> ?? [];
      var reason=session.DescribeBlockingReason()??"";
      if(session.Unknown.Count!=mode.Count(c=>c!='D')||session.Unknown.Any(u=>u.ArgumentsJson!="{}"))return "lost";
      return session.RequiresReconciliation+"|"+string.Concat(retry.Select(x=>x.InvocationId[0]))+"|"+string.Concat(mode.Where(ch=>reason.Contains(ch+"call")));
    }
    return Read().GetAwaiter().GetResult();
}''',
    [('safe','Inspect("F")','False|F|'),('keep-old','Inspect("L")','True||L'),('keep-complete','Inspect("D")','False||')],
    [('mixed','Inspect("FT")','True|F|T'),('keep-string','Inspect("S")','True||S')],
    [('safe-order','Inspect("BFA")','False|BFA|'),('missing-and-safe','Inspect("LFD")','True|F|L'),('combined','Inspect("FSAT")','True|FA|ST'),('keep-risk','Inspect("T")','True||T')])
finish()
