#!/usr/bin/env python3
"""Pin new historical scenarios and original reserved tasks. No models or mutations of old catalogs."""
import hashlib
import json
import subprocess
from pathlib import Path

repo = Path(__file__).resolve().parents[3]
root = repo / "spike/Dougong.Evolution.Experiment/corpus-boundary"

def git(*args):
    return subprocess.check_output(["git", *args], cwd=repo).decode()

def digest(data):
    return hashlib.sha256(data).hexdigest().upper()

def pin(revision, path):
    data = subprocess.check_output(["git", "show", revision + ":" + path], cwd=repo)
    return dict(Path=path, Blob=git("rev-parse", revision + ":" + path).strip(), Sha256=digest(data))

def files(revision, directory):
    return [p for p in git("ls-tree", "-r", "--name-only", revision, directory).splitlines() if p.endswith(".cs")]

terminal = "src/Dougong.Cli/Terminal/"
agent = "src/Dougong.Agent/"
tasks = []
def add(name,rev,path,support,contract,setup,public,probe,acceptance):
    after = git('rev-parse',rev).strip()
    before = git('rev-parse',rev+'^').strip()
    code = """using System.Text.Json;
using """ + ('Dougong.Agent' if path.startswith(agent) else 'Dougong.Cli.Terminal') + """;
var checks = new List<object>();
void Check(string name, Func<bool> test)
{
    try { bool ok = test(); checks.Add(new {Name=name, Passed=ok, Expected="true", Actual=ok.ToString()}); }
    catch(Exception e) { checks.Add(new {Name=name, Passed=false, Expected="true", Actual=e.GetType().Name}); }
}
""" + setup + '\n'
    for group, cases in [('public',public),('probe',probe),('acceptance',acceptance)]:
        code += 'if (args[0] is "'+group+'"' + (' or "probe"' if group=='public' else '') + ')\n{\n'
        for label,expr in cases:
            code += f'    Check("{label}", () => {expr});\n'
        code += '}\n'
    code += 'Console.WriteLine(JsonSerializer.Serialize(checks));\n'
    driver = root/'drivers'/(name+'.cs.txt')
    driver.write_text(code)
    def names(data): return [k for k,v in data]
    def fails(data): return [k for k,v in data if not k.startswith('keep-')]
    tasks.append(dict(Id=name,Split='development',Family=name,IndependenceGroup=after,Before=before,After=after,
        TargetBefore=pin(before,path),TargetAfter=pin(after,path),SupportRevision=after,SupportFiles=[pin(after,p) for p in support],
        Contract=contract,Driver='drivers/'+driver.name,DriverSha256=digest(driver.read_bytes()),
        Packages={'Microsoft.Extensions.AI.Abstractions':'10.11.0'} if name=='scalar-status' else {},
        Cases=dict(public=names(public),probe=names(public+probe),acceptance=names(acceptance)),
        ExpectedBeforeFailures=dict(public=fails(public),probe=fails(public+probe),acceptance=fails(acceptance))))
add('wordmark-space','c0d230a',terminal+'BigText.cs',[terminal+'Palette.cs'],
    'Fix TryRender for available height. Negative means unknown, zero is exhausted. Prefer a fitting single row of glyphs with its trailing blank, otherwise two rows separated by one blank. Reserve only explicitly requested rows. Preserve width thresholds and glyph content.',
    'int W=BigText.SingleLineWidth, S=BigText.StackedLineWidth;',
    [('zero-height','BigText.TryRender(W,0) is null'),('keep-wide','BigText.TryRender(W,50)?.Count==5')],
    [('stacked-exact-11','BigText.TryRender(S,11)?.Count==11'),('single-default-6','BigText.TryRender(W,6)?.Count==5'),('keep-unknown','BigText.TryRender(S,-1)?.Count==11')],
    [('stacked-with-reserve','BigText.TryRender(S+1,14,3)?.Count==11'),('keep-short','BigText.TryRender(S,12,2) is null'),('keep-narrow','BigText.TryRender(S-1,-2) is null'),('default-surplus','BigText.TryRender(W+2,8)?.Count==5')])
add('scalar-status','11737c4',terminal+'StatusLine.cs',[terminal+'DisplayWidth.cs',terminal+'ActivityState.cs']+files('11737c4',agent),
    'Use the supplied shared display width rules throughout status and activity formatting. Ellipsize by display cells without splitting supplementary characters. Keep the existing margin, ASCII formatting, unbounded widths and public API.',
    'string Line(string model,int w)=>StatusLine.RenderStatus(model,null,0,TimeSpan.Zero,w);',
    [('emoji-no-half','Line("😀xyz",4)=="  …"'),('keep-ascii','Line("abc",5)=="  ab…"')],
    [('zero-width-joiner','Line("a\\u200dbcd",5)=="  a\\u200db…"'),('keep-emoji-fit','Line("😀xyz",5)=="  😀…"')],
    [('mixed','Line("A😀abc",5)=="  A…"'),('variation-selector','Line("x\\ufe0fyza",5)=="  x\\ufe0fy…"'),('keep-wide','Line("中a",5)=="  中…"'),('keep-unlimited','Line("abcdef",0).StartsWith("  abcdef")')])
add('preview-limit','2f91a89',agent+'RepeatToolReminder.cs',[],
    'Reject nonpositive argumentsPreviewChars at construction with ArgumentOutOfRangeException. Preserve existing reminder thresholds, exact argument identity, transparent tools and truncation within the inclusive preview cap.',
    """bool Reject(int n){try{_=new RepeatToolReminder(argumentsPreviewChars:n);return false;}catch(ArgumentOutOfRangeException ex){return ex.ParamName=="argumentsPreviewChars" && Equals(ex.ActualValue,n);}}
string Preview(int n){var r=new RepeatToolReminder([2],n);var x=JsonSerializer.SerializeToElement(123);r.Observe("read",x);return r.Observe("read",x)!.ArgumentsPreview;}""",
    [('zero','Reject(0)'),('keep-normal','Preview(3)=="123"')],
    [('negative-one','Reject(-1)'),('keep-one','Preview(1)=="…"')],
    [('minimum','Reject(int.MinValue)'),('other-negative','Reject(-27)'),('keep-two','Preview(2)=="1…"'),('keep-large','Preview(999)=="123"')])
add('clip-head','0e3967c',agent+'ToolResultLimits.cs',[],
    'For oversized results cap the retained prefix at half the input and HeadChars. Keep the suffix within remaining input and TailChars. Report the exact omitted and original counts and warn in Chinese against treating clipped text as complete. Preserve short inputs and truncation flag.',
    """bool Clip(int n,int head){var text=new string('a',n-6000)+new string('z',6000);var s=ToolResultLimits.Clamp(text,out var flag);return flag && s.TakeWhile(c=>c=='a').Count()==head && s.EndsWith(new string('z',6000)) && s.Contains((n-head-6000).ToString()) && s.Contains(n.ToString()) && s.Contains("不");}""",
    [('prefix-33000','Clip(33000,16500)'),('keep-short','ToolResultLimits.Clamp("ok",out var t)=="ok" && !t')],
    [('odd-near-limit','Clip(32001,16000)'),('long-capped','Clip(65000,24000)')],
    [('below-transition','Clip(47999,23999)'),('at-transition','Clip(48000,24000)'),('above-transition','Clip(50003,24000)'),('keep-exact','ToolResultLimits.Clamp(new string(\'x\',32000),out var t).Length==32000 && !t')])
reserved = json.loads((root.parent/'corpus-live/catalog.json').read_text())['Tasks'][-2:]
data=json.dumps(dict(Tasks=tasks+reserved),ensure_ascii=False,indent=2).encode()
(root/'catalog.json').write_bytes(data)
print(digest(data))
