#!/usr/bin/env python3
from boundary_catalog import agent, files, terminal, writer

add, finish = writer("corpus-transaction", {"Microsoft.Extensions.AI.Abstractions":"10.11.0"})
ai="src/Dougong.Ai/"
add('wire-fields','e398ff9',ai+'OpenAiChatCompletionsFormat.cs',
    [ai+f+'.cs' for f in ('ChatProtocol','ChatWireFormat','WireCompat')]+files('e398ff9',agent),
    'Support optional WireCompat? compat=null construction with WireCompat.Default fallback. Map the neutral AgentPropertyKeys.Reasoning key to compat.ReasoningField on requests and back in decoder updates, including fragmented and reasoning-only streams. Write MaxOutputTokens only when provided and compat.MaxTokensField is nonempty. Preserve zero-argument source calls, default wire names, normal text, finish and tool behavior. Out(field,capName,limit) tests synthetic metadata with value abc. In(field) decodes two synthetic fragments and returns neutral metadata.',
    '''OpenAiChatCompletionsFormat Format(string field,string? cap){
    var ctor=typeof(OpenAiChatCompletionsFormat).GetConstructor([typeof(WireCompat)]);
    return ctor==null?new OpenAiChatCompletionsFormat():(OpenAiChatCompletionsFormat)ctor.Invoke([new WireCompat{ReasoningField=field,MaxTokensField=cap}]);
}
string Out(string field,string? cap,int? n){
    var msg=new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant,"ok"){
        AdditionalProperties=new(){[Dougong.Agent.AgentPropertyKeys.Reasoning]="abc"}};
    var body=Format(field,cap).BuildBody("demo",[msg],new(){MaxOutputTokens=n},true);
    var item=body["messages"]![0]!;
    if(item["content"]?.ToString()!="ok")return "lost";
    if(field!="reasoning_content" && item["reasoning_content"]!=null)return "duplicate";
    return (item[field]?.ToString()??"-")+"|"+(body[cap??"max_tokens"]?.ToString()??"-");
}
string In(string field){
    var decoder=Format(field,null).CreateDecoder();
    var updates=new List<Microsoft.Extensions.AI.ChatResponseUpdate>();
    foreach(var part in new[]{"a","bc"}){
        var delta=new Dictionary<string,string>{{field,part}};
        decoder.Decode(JsonSerializer.Serialize(new{choices=new[]{new{index=0,delta}}}),updates);
    }
    updates.AddRange(decoder.Flush());
    return string.Concat(updates.Select(u=>u.AdditionalProperties?.TryGetValue(Dougong.Agent.AgentPropertyKeys.Reasoning,out var x)==true?x?.ToString():""));
}
string Plain(){
    var body=new OpenAiChatCompletionsFormat().BuildBody("demo",[new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User,"ok")],new(){MaxOutputTokens=42},false);
    return body["max_tokens"]==null?body["messages"]![0]!["content"]!.ToString():"unexpected";
}''',
    [('custom','Out("meta","max_tokens",31)','abc|31'),('receive','In("meta")','abc'),('keep-plain','Plain()','ok')],
    [('default','Out("reasoning_content",null,31)','abc|-'),('no-limit','Out("private_note","limit",null)','abc|-')],
    [('empty','Out("analysis_note","",19)','abc|-'),('other','Out("note","max_completion_tokens",77)','abc|77'),('neutral','In("reasoning_content")','abc'),('rename','In("aux")','abc')])
add('theme-freeze','2ae6629',terminal+'Palette.cs',[],
    'Replace hardcoded accent, prompt and muted colors with a frozen process theme. Expose public PaletteSet(string Accent,string Muted) and static Theme with CurrentName, Current, Effective, Mono, Zhugou and OverrideForTesting(PaletteSet?). Read DOUGONG_THEME once. Case-insensitive zhugou selects #C0392B, otherwise mono #E8E8E8. Both use #7A7A7A muted. Prompt follows accent. Override affects Effective and Palette only, null restores the frozen selection. Preserve semantic colors. Shade(value) tests an isolated first read, then changes the variable to confirm stable output.',
    '''string Shade(string value){
    var assembly=typeof(Palette).Assembly;
    var context=new global::System.Runtime.Loader.AssemblyLoadContext(null,true);
    try{
        Environment.SetEnvironmentVariable("DOUGONG_THEME",value);
        var loaded=context.LoadFromAssemblyPath(assembly.Location);
        var p=loaded.GetType("Dougong.Cli.Terminal.Palette")!;
        var t=loaded.GetType("Dougong.Cli.Terminal.Theme");
        string Read(string name)=>(p.GetProperty(name)?.GetValue(null)??p.GetField(name)?.GetValue(null))?.ToString()??"";
        var first=Read("Accent");
        Environment.SetEnvironmentVariable("DOUGONG_THEME",value=="mono"?"zhugou":"mono");
        return first+"|"+Read("Prompt")+"|"+Read("Muted")+"|"+t?.GetProperty("CurrentName")?.GetValue(null);
    }finally{context.Unload();}
}
string Override(){
    Environment.SetEnvironmentVariable("DOUGONG_THEME","mono");
    var t=typeof(Palette).Assembly.GetType("Dougong.Cli.Terminal.Theme");
    var set=typeof(Palette).Assembly.GetType("Dougong.Cli.Terminal.PaletteSet");
    if(t==null||set==null)return "missing";
    var replace=t.GetMethod("OverrideForTesting")!;
    var old=t.GetProperty("Current")!.GetValue(null);
    replace.Invoke(null,[Activator.CreateInstance(set,"red","grey")]);
    var val=Palette.Prompt+"|"+Palette.Muted+"|"+ReferenceEquals(old,t.GetProperty("Current")!.GetValue(null));
    replace.Invoke(null,[null]);
    return val+"|"+Palette.Accent;
}
string Colors()=>Palette.Ok+"|"+Palette.Warn+"|"+Palette.Error;''',
    [('mono','Shade("mono")','#E8E8E8|#E8E8E8|#7A7A7A|mono'),('keep-semantic','Colors()','#4CAF50|#FF8C00|#EF5350')],
    [('alternate','Shade("zhugou")','#C0392B|#C0392B|#7A7A7A|zhugou')],
    [('upper','Shade("ZHUGOU")','#C0392B|#C0392B|#7A7A7A|zhugou'),('other','Shade("other")','#E8E8E8|#E8E8E8|#7A7A7A|mono'),('reset','Override()','red|grey|True|#E8E8E8')])
finish()
