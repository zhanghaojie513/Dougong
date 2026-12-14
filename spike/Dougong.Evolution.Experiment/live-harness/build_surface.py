#!/usr/bin/env python3
from boundary_catalog import agent, files, writer
add, finish = writer("corpus-surface", {"Microsoft.Extensions.AI.Abstractions":"10.11.0"})
add('handle-lifecycle','f085713',agent+'Subagent.cs',[f for f in files("f085713",agent) if not f.endswith('/SubagentTools.cs')],
    'Make the subagent lifecycle observable. A fresh handle must be running, not completed. Append Running to SubagentStatus preserving ordinals. On SubagentHandle expose public CurrentStatus, IsRunning, StartedAt (UTC DateTimeOffset), ParentTurnId (nullable string init), IsCancellationRequested and event Action<SubagentHandle>? Changed. Public void Complete(SubagentResult) must publish result and completion before notifying, once even with repeated calls, tolerate observer exceptions, and be used by the runner. SubagentRegistry exposes public events Action<SubagentHandle>? Started and Completed. Forward handle completion only until unregister, preserve cancellation and limits. Test functions return actual observable state after registration and manual completion.',
    '''string Observe(string mode){
    var registry=new SubagentRegistry();
    using var handle=new SubagentHandle("i","label");
    object? Get(string key)=>typeof(SubagentHandle).GetProperty(key)?.GetValue(handle);
    if(mode=="new")return $"{handle.IsCompleted}|{Get("CurrentStatus")}|{Get("IsRunning")}";
    if(mode=="stamp")return Get("StartedAt") is DateTimeOffset stamp && stamp.Offset==TimeSpan.Zero && stamp<=DateTimeOffset.UtcNow?"utc":"missing";
    if(mode=="cancel"){handle.Cancel();return Get("IsCancellationRequested")?.ToString()??"missing";}
    if(mode=="enum")return string.Join(",",Enum.GetNames<SubagentStatus>());
    if(mode=="identity")return handle.Id+"|"+handle.Label;
    var order=new List<string>();
    Action<SubagentHandle> start=h=>order.Add("start");
    Action<SubagentHandle> stop=h=>order.Add("stop");
    Action<SubagentHandle> change=h=>{
        order.Add(h.IsCompleted && h.Result!=null?"ready":"early");
        if(mode=="throw")throw new InvalidOperationException();
    };
    typeof(SubagentRegistry).GetEvent("Started")?.AddEventHandler(registry,start);
    typeof(SubagentRegistry).GetEvent("Completed")?.AddEventHandler(registry,stop);
    registry.RegisterAsync(handle).GetAwaiter().GetResult();
    if(mode=="detached")registry.UnregisterAsync(handle.Id).GetAwaiter().GetResult();
    typeof(SubagentHandle).GetEvent("Changed")?.AddEventHandler(handle,change);
    var finish=typeof(SubagentHandle).GetMethod("Complete");
    void End()=>finish?.Invoke(handle,[new SubagentResult(handle.Id,SubagentStatus.Completed,"ok",null,1)]);
    End();
    if(mode=="twice")End();
    if(mode=="status")return $"{Get("CurrentStatus")}|{Get("IsRunning")}";
    return string.Join(",",order.Order());
}''',
    [('new','Observe("new")','False|Running|True'),('normal','Observe("normal")','ready,start,stop'),('keep-id','Observe("identity")','i|label')],
    [('detached','Observe("detached")','ready,start'),('status','Observe("status")','Completed|False'),('enum','Observe("enum")','Completed,Failed,Cancelled,Running')],
    [('duplicate','Observe("twice")','ready,start,stop'),('observer','Observe("throw")','ready,start,stop'),('cancel','Observe("cancel")','True'),('stamp','Observe("stamp")','utc')],surface={
        "Dougong.Agent.SubagentHandle":["StartedAt","ParentTurnId","IsCancellationRequested","CurrentStatus","IsRunning","Changed","Complete"],
        "Dougong.Agent.SubagentRegistry":["Started","Completed"],
        "Dougong.Agent.SubagentStatus":["Running"]})
kernel='src/Dougong.Kernel/'
add('diagnostic-stage','29497ff',kernel+'PluginDiagnostic.cs',[kernel+'PluginFailureStage.cs'],
    'Extend the existing public PluginDiagnostic positional record with optional PluginFailureStage Stage (default Unknown) and nullable string Hint (default null). Retain two-argument construction and preserve StateDeltaKind ordinals and diagnostic value equality.',
    '''string Diagnostic(string mode){
    var type=typeof(PluginDiagnostic);
    var old=new PluginDiagnostic("c","m");
    if(mode=="old")return old.Code+"|"+old.Message;
    if(mode=="enum")return string.Join(",",Enum.GetNames<StateDeltaKind>());
    if(mode=="default")return type.GetProperty("Stage")?.GetValue(old)+"|"+type.GetProperty("Hint")?.GetValue(old);
    var ctor=type.GetConstructors().SingleOrDefault(c=>c.GetParameters().Length==4);
    if(ctor==null)return "missing";
    var next=ctor.Invoke(["c","m",PluginFailureStage.Drain,"try"]);
    if(mode=="compare")return old.Equals(next).ToString();
    if(mode=="optional")return ctor.GetParameters().Skip(2).All(p=>p.IsOptional).ToString();
    return type.GetProperty("Stage")?.GetValue(next)+"|"+type.GetProperty("Hint")?.GetValue(next);
}''',
    [('new','Diagnostic("new")','Drain|try'),('keep-old','Diagnostic("old")','c|m')],
    [('default','Diagnostic("default")','Unknown|')],
    [('optional','Diagnostic("optional")','True'),('equality','Diagnostic("compare")','False'),('keep-enum','Diagnostic("enum")','StateChange,Registered,Removed')],surface={'Dougong.Kernel.PluginDiagnostic':['Stage','Hint']})
finish()
