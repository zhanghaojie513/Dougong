from boundary_catalog import files, writer
add, finish = writer("corpus-read-first", {"Microsoft.Extensions.AI.Abstractions":"10.11.0"})
k="src/Dougong.Kernel/"
add("cursor-view","594fc0b",k+"KernelStateView.cs",[p for p in files("594fc0b",k) if "DougongKernel" not in p and "RevisionSubscription" not in p],
    "Enable revision cursor resumption. KernelStateView's internal constructor accepts a nullable snapshot (null means retain caller state), plus trailing optional bool requiresResync=false exposed as get-only RequiresResync. Keep revision, changes and disposal semantics. Extend StateDelta with trailing optional PluginId? Partition=null without changing its resync flag. Preserve old construction and record value semantics.",
    '''string View(string mode){
    var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
    var ctor=typeof(KernelStateView).GetConstructors(flags).Single();
    var sub=new MemoryStream();
    if(mode=="dispose"){
        using(var view=new KernelStateView(9,[],null!,sub)){}
        return sub.CanRead.ToString();
    }
    if(mode=="nullable")return new System.Reflection.NullabilityInfoContext().Create(typeof(KernelStateView).GetProperty("Snapshot")!).ReadState.ToString();
    if(mode=="default")return typeof(KernelStateView).GetProperty("RequiresResync")?.GetValue(new KernelStateView(1,[],null!,sub))?.ToString()??"missing";
    if(mode=="cursor"){
        var view=(KernelStateView)ctor.Invoke([12L,null,null,sub,true]);
        return $"{view.Revision}|{view.Snapshot==null}|{typeof(KernelStateView).GetProperty("RequiresResync")?.GetValue(view)}";
    }
    if(mode=="optional")return ctor.GetParameters().Last().DefaultValue?.ToString()??"missing";
    var d=typeof(StateDelta).GetConstructors().Single();
    if(mode=="legacy")return new StateDelta(3,null,true).ResyncRequired.ToString();
    if(mode=="none")return d.GetParameters().Last().DefaultValue==null?"null":"other";
    var delta=(StateDelta)d.Invoke([3L,null,true,new PluginId("p")]);
    if(mode=="equality")return delta.Equals(new StateDelta(3,null,true)).ToString();
    return $"{delta.ResyncRequired}|{typeof(StateDelta).GetProperty("Partition")?.GetValue(delta)}";
}''',
    [('cursor','View("cursor")','12|True|True'),('partition','View("partition")','True|p'),('keep-flag','View("legacy")','True')],
    [('nullable','View("nullable")','Nullable'),('default','View("default")','False')],
    [('optional','View("optional")','False'),('none','View("none")','null'),('equality','View("equality")','False'),('keep-dispose','View("dispose")','False')],
    surface={"Dougong.Kernel.KernelStateView":["RequiresResync"],"Dougong.Kernel.StateDelta":["Partition"]})
add("display-info","7aa838b",k+"PluginManifest.cs",[k+"PluginId.cs",k+"PluginDisplayInfo.cs"],
    "Expose optional plugin display metadata from PluginManifest. Append PluginDisplayInfo? display=null to its public constructor, retain the supplied instance as a get-only nullable Display, and preserve the distinction between absent and empty display metadata. Keep existing factories, validation and collection copying intact.",
    '''string Metadata(string mode){
    var ctor=typeof(PluginManifest).GetConstructors().Single();
    var p=typeof(PluginManifest).GetProperty("Display");
    var old=PluginManifest.Create("app","1");
    if(mode=="factory")return old.Id.Value+"|"+old.Version;
    if(mode=="invalid")return PluginManifest.Create(" ","1").Version;
    if(mode=="default")return p!=null&&p.GetValue(old)==null?"absent":"bad";
    if(mode=="readonly")return p?.CanWrite.ToString()??"missing";
    if(mode=="optional")return ctor.GetParameters().Last().Name+"|"+ctor.GetParameters().Last().IsOptional;
    var info=new PluginDisplayInfo{Title=mode=="empty"?" ":"Demo",Author=mode=="empty"?null:"team"};
    var m=ctor.Invoke([old.Id,"1",null,null,null,info]);
    var item=(PluginDisplayInfo?)p?.GetValue(m);
    if(mode=="empty")return item?.IsEmpty.ToString()??"missing";
    if(mode=="same")return ReferenceEquals(item,info).ToString();
    return item?.Title+"|"+item?.Author;
}''',
    [('named','Metadata("named")','Demo|team'),('keep-factory','Metadata("factory")','app|1')],
    [('default','Metadata("default")','absent'),('empty','Metadata("empty")','True')],
    [('identity','Metadata("same")','True'),('readonly','Metadata("readonly")','False'),('optional','Metadata("optional")','display|True'),('keep-invalid','Metadata("invalid")','ArgumentException')],
    surface={"Dougong.Kernel.PluginManifest":["Display"]})
finish()
