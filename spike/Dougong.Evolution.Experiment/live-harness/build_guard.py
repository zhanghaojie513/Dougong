#!/usr/bin/env python3
import json
from boundary_catalog import agent, files, terminal, writer

add, finish = writer("corpus-guard", {})
def case(name,schema,value,expected):
    return (name,'Validate('+json.dumps(schema)+','+json.dumps(value)+')',expected)
add('schema-union','5ccd6d6',agent+'ToolSchemaValidator.cs',[],
    'Support type unions and draft-4 boolean exclusive bounds as well as numeric exclusive bounds on nested arguments. Validate malformed type declarations with readable errors at the property path. Preserve constraints after a union matches, ordinary types and existing unsupported keyword diagnostics. Do not coerce values or throw on these forms.',
    '''string Validate(string schema,string value){
    var s=JsonDocument.Parse("{\\"properties\\":{\\"count\\":"+schema+"}}");
    var v=JsonDocument.Parse("{\\"count\\":"+value+"}");
    var result=ToolSchemaValidator.Validate(s.RootElement,v.RootElement);
    return result==null?"valid":result.Contains("count")?"rejected":"no path";
}''',
    [case('union-mismatch','{"type":["string","null"]}','1','rejected'),case('exclusive-low','{"minimum":1,"exclusiveMinimum":true}','1','rejected'),case('keep-null','{"type":["number","null"]}','null','valid')],
    [case('empty-type','{"type":[]}','4','rejected'),case('false-high','{"maximum":4,"exclusiveMaximum":false}','4','valid'),case('keep-after-match','{"type":["number","null"],"minimum":4}','3','rejected')],
    [case('invalid-kind','{"type":true}','false','rejected'),case('invalid-array','{"type":[3,null]}','2','rejected'),case('exclusive-high','{"maximum":9,"exclusiveMaximum":true}','9','rejected'),case('keep-numeric','{"exclusiveMinimum":5}','5','rejected'),case('keep-later','{"type":["null","boolean"]}','true','valid'),case('low-off','{"minimum":3,"exclusiveMinimum":false}','3','valid')])
add('panel-unknown','e986b1f',terminal+'StartupPanel.cs',[terminal+'StartupSummary.cs',terminal+'DisplayWidth.cs'],
    'RenderRight must distinguish unavailable tool discovery from a known empty list. Use ToolsKnown as authoritative for the tool section and footer, show a clear unavailable message and ? tools when unknown, and preserve known entries, skill counts and version.',
    '''string Panel(bool known,int count,int width){
    var summary=new StartupSummary("v4","m","p","w","s",Enumerable.Repeat("example",count).ToArray(),[],3,[]){ToolsKnown=known};
    var lines=StartupPanel.RenderRight(summary,width);
    var text=string.Join(" ",lines);
    return (text.Contains("example")?"listed":text.Contains("无已注册工具")?"empty":"unavailable")+"|"+lines.Last();
}''',
    [('unknown','Panel(false,0,100)','unavailable|? tools · 3 skills · v4'),('keep-empty','Panel(true,0,100)','empty|0 tools · 3 skills · v4')],
    [('unavailable-stale','Panel(false,1,70)','unavailable|? tools · 3 skills · v4'),('keep-list','Panel(true,1,70)','listed|1 tools · 3 skills · v4')],
    [('unknown-many','Panel(false,3,55)','unavailable|? tools · 3 skills · v4'),('keep-many','Panel(true,3,55)','listed|3 tools · 3 skills · v4'),('unknown-wide','Panel(false,0,120)','unavailable|? tools · 3 skills · v4')])
finish()
