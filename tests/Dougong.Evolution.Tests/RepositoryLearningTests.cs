using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryLearningTests
{
    [Fact]
    public void ColdLearningBindsPatchChecksAndDispatchToTheApprovedBatch()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            const string id="task";
            var plan=new SdkPatchValidationPlan(root.FullName,new string('b',40),[],
                [new("behavior",Path.GetFullPath("checker"),[],10)])
                {PreflightChecks=[new("smoke",Path.GetFullPath("checker"),[])]};
            var task=new RepositoryRepairTask(id,"Test issue",new(),plan){SymptomOnly=true,Upstream=true};
            var raw=JsonSerializer.SerializeToUtf8Bytes(new RepositoryRepairBatch([task],[]));
            var repair=new RepositoryRepair(raw,HarnessFiles.Hash(raw));
            var folder=Path.Combine(root.FullName,repair.Digest,id,"baseline");
            var validationId=Guid.NewGuid().ToString("N");
            var dir=Directory.CreateDirectory(Path.Combine(folder,validationId)).FullName;
            var dispatch=Guid.NewGuid().ToString("N");
            var web=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            void Save(string path,object value)=>File.WriteAllBytes(Path.Combine(folder,path+".json"),JsonSerializer.SerializeToUtf8Bytes(value,web));
            Save("intent-1",new{id,dispatch,reuse=false,attempt=1,digest=repair.Digest});
            Save("application-1",new{dispatch});
            Save("request-1",new{id,dispatch,reuse=false,firstOnly=true,coordinated=true,usage=new{tokens=25,currency="PLAN"}});
            const string diff="-    if amount:\n+    if amount is not None:\n";
            var patch=Path.Combine(dir,"candidate.diff");
            File.WriteAllText(patch,diff);
            var patchHash=HarnessFiles.Hash(File.ReadAllBytes(patch));
            Save(Path.Combine(dir,"plan"),new{plan,patchHash});
            SdkRepositoryCheckResult Check(string phase,int exitCode,string output,string name="behavior")
            {
                var path=Path.Combine(dir,phase+"-"+name);
                Save(path,new{exitCode,timedOut=false,truncated=false,output});
                return new(name,phase,exitCode,false,path+".json",1);
            }
            Check("preflight",0,"ok","smoke");
            var validation=new SdkPatchValidationResult(validationId,SdkPatchValidationOutcome.ReviewReady,
                plan.BaseCommit,patchHash,dir,[Check("baseline",10,"[false,true]"),Check("candidate",0,"[true,true]")],true,true,"ready");
            Save(Path.Combine(dir,"result"),validation);
            Save("run",new RepositoryRepairRun(id,false,[],[25],1,validation));
            RepositoryLesson Learn()=>repair.LearnFromColdRun(id,root.FullName);
            var lesson=Learn();
            Assert.Equal(diff,lesson.Change);
            Assert.Equal([false,true],lesson.Before);
            File.AppendAllText(patch,"extra");
            Assert.Throws<InvalidDataException>(()=>Learn());
            File.WriteAllText(patch,diff);
            Check("candidate",0,"[true,false]");
            Assert.Throws<InvalidDataException>(()=>Learn());
            Check("candidate",0,"[true,true]");
            Check("preflight",1,"failed","smoke");
            Assert.Throws<InvalidDataException>(()=>Learn());
            Check("preflight",0,"ok","smoke");
            Save("application-1",new{dispatch="other"});
            Assert.Throws<InvalidDataException>(()=>Learn());
        }
        finally {root.Delete(true);}
    }
}
