#!/usr/bin/env python3
from boundary_catalog import agent, files, terminal, writer

add, finish = writer("corpus-actions", {"Microsoft.Extensions.AI.Abstractions":"10.11.0","Tomlyn":"2.10.1"})

add('retain-window','5e226a6',agent+'ContextCompaction.cs', files('5e226a6',agent),
    'Extend SlidingWindowCompactor with optional double retainRatio=0.16 after triggerRatio. Validate nonnegative head/tail and 0 < retainRatio < triggerRatio < 1 at construction. Keep the larger of the count floor and the longest contiguous suffix fitting the retention share of effective input (content estimates only). Leave at least one compressible message beyond the head when available. Preserve trigger, force, plan protection and tool pairing. Tail(count,head,floor,effectiveTokens,ASCIICharsPerMessage,ratio=.16) returns retained message count under force.',
    '''string Tail(int count,int head,int floor,int budget,int bytes,double ratio=.16){
    var ctor=typeof(SlidingWindowCompactor).GetConstructors().OrderByDescending(c=>c.GetParameters().Length).First();
    try{
      var instance=(SlidingWindowCompactor)ctor.Invoke(ctor.GetParameters().Length==4?[head,floor,.75,ratio]:[head,floor,.75]);
      var messages=Enumerable.Range(0,count).Select(i=>new AgentMessage(AgentRole.User,new string('a',bytes))).ToArray();
      var plan=instance.Plan(new CompactionInput(messages,budget+100,100,0),true);
      return plan is null?"none":(count-plan.LastIndex-1).ToString();
    }catch(global::System.Reflection.TargetInvocationException ex) when(ex.InnerException is ArgumentOutOfRangeException){return "invalid";}
}''',
    [('ratio','Tail(20,2,1,100,8)','8'),('keep-floor','Tail(12,2,4,100,40)','4'),('negative-tail','Tail(8,2,-1,100,8)','invalid')],
    [('short','Tail(4,2,6,100,8)','1'),('equal-trigger','Tail(14,2,1,100,8,.75)','invalid'),('custom','Tail(16,2,2,100,12,.30)','10')],
    [('exact','Tail(19,1,0,150,12)','8'),('all-fit','Tail(10,3,1,900,4)','6'),('keep-no-room','Tail(2,2,1,100,4)','none'),('zero-retain','Tail(15,1,2,100,8,0)','invalid'),('keep-count','Tail(16,3,5,50,80)','5'),('fraction','Tail(20,2,0,101,12,.22)','7')])
ai="src/Dougong.Ai/"
add('provider-append','7ec1137',ai+'ProviderConfigWriter.cs',files('7ec1137',ai)+files('7ec1137',agent),
    'Extend UpdateProvider with a trailing optional string? baseUrl=null. Honor an explicit endpoint on file creation and existing provider updates. When adding a missing built-in table to an existing file use preset metadata, require a nonblank model, preserve unrelated text including comments, retain WriteAtomic platform newline normalization, optionally set the root default and back up the original. Never silently create unknown tables. Preserve the existing no-op and malformed TOML behavior. Write(mode,selectDefault,crlf,model) tests OpenAI preset creation, append or override.',
    r'''string Write(string mode,bool changeDefault,bool crlf,string? model="m"){
    string nl=crlf?"\r\n":"\n";
    string old="# keep"+nl+"default_provider = \"other\""+nl+"[providers.other]"+nl+"model = \"x\"";
    if(mode=="update")old+=nl+"[providers.openai]"+nl+"model = \"before\""+nl+"base_url = \"https://old.invalid\""+nl;
    var path=Path.GetFullPath(Guid.NewGuid().ToString("N")+".toml");
    if(mode!="create")File.WriteAllText(path,old);
    var method=typeof(ProviderConfigWriter).GetMethods().Where(m=>m.Name=="UpdateProvider").OrderByDescending(m=>m.GetParameters().Length).First();
    string? endpoint=mode is "update" or "create"?"https://new.invalid":null;
    object?[] input=[path,mode=="unknown"?"unknown":"openai",model,changeDefault];
    var r=(ProviderConfigWriter.WriteResult)method.Invoke(null,method.GetParameters().Length==5?[..input,endpoint]:input)!;
    if(!r.Succeeded)return File.ReadAllText(path)==old?"unchanged":"damaged";
    var text=File.ReadAllText(path);
    if(mode!="create" && (r.BackupPath==null || File.ReadAllText(r.BackupPath)!=old))return "backup";
    if(mode!="create" && (!text.Contains("# keep") || !text.Contains("[providers.other]")))return "lost";
    if(endpoint!=null)return text.Contains(endpoint)?"override":"no override";
    if(crlf && (text.Replace(Environment.NewLine,"").Contains('\r') || !text.Contains(Environment.NewLine+"[providers.openai]")))return "newline";
    if(!text.Contains("[providers.openai]") || !text.Contains("https://api.openai.com/v1") || !text.Contains("OPENAI_API_KEY"))return "preset";
    return text.Contains("default_provider = \"openai\"")?"selected":"preserved";
}''',
    [('append','Write("append",false,false)','preserved'),('endpoint','Write("update",false,false)','override'),('keep-unknown','Write("unknown",true,false)','unchanged')],
    [('default','Write("append",true,false)','selected'),('create','Write("create",true,false)','override'),('keep-blank','Write("append",false,false," ")','unchanged')],
    [('windows','Write("append",false,true)','preserved'),('select-crlf','Write("append",true,true)','selected'),('update-only','Write("update",false,false,null)','override'),('keep-missing','Write("append",true,false,null)','unchanged')])
finish()
