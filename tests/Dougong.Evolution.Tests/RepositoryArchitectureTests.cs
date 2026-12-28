using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryArchitectureTests
{
    [Fact]
    public void WeakSemanticsCannotFallThroughToLegacyMatching()
    {
        const string issue="Null object lookup fails.";
        var lesson=new RepositoryLesson(new string('b',40),"Handle missing values.",
            "+++ b/other.js\n+  obj = obj || {};",[false,true],[true,true]);
        var index=new RepositorySemanticIndex("fixture",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key(lesson.Summary)]=[0,1]});
        var sites=new[]{new RepositoryUpstream.Site("test.js",1,"read")};
        var files=new Dictionary<string,string>{{"test.js","function read(data,i) {\n  return data[i];\n}"}};
        Assert.Single(new RepositoryUpstream(sites,files,issue,[lesson],true).Evidence);
        Assert.Empty(new RepositoryUpstream(sites,files,issue,[lesson],true,index,[]).Evidence);
    }

    [Fact]
    public void SharedSyntaxWithoutDomainOrOperationIsInsufficient()
    {
        const string issue="Discount totals change for wholesale customers.";
        var lesson=new RepositoryLesson(new string('c',40),"Decode a message from a queue.",
            "-    return decode(data[0])\n+    return decode(data[1])",[true,false],[true,true]);
        var index=new RepositorySemanticIndex("fixture",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key(lesson.Summary)]=[.6f,.8f]});
        Assert.Empty(index.Rank(issue,[lesson],["    return decode(items[0])"]));
        index.Vectors[RepositorySemanticIndex.Key(lesson.Summary)]=[1,0];
        Assert.Empty(index.Rank(issue,[lesson],["    return charge(items[0])"]));
    }

    [Fact]
    public void ParaphraseNeedsCompatibleRemovedCodeAndVerifiedHistory()
    {
        const string problem="A vacant basket crashes at checkout.";
        var lesson=new RepositoryLesson(new string('a',40),"Guard the initial read of an empty sequence.",
            "--- a/shop.py\n+++ b/shop.py\n-    return prices[0]\n+    return prices[0] if prices else None",[false,true],[true,true]);
        var vectors=new RepositorySemanticIndex("fixture",new(){
            [RepositorySemanticIndex.Key(problem)]=[1,0],
            [RepositorySemanticIndex.Key(lesson.Summary)]=[.9f,.1f]});
        vectors.Validate([problem,lesson.Summary]);
        var body=new[]{"    return purchases[0]"};
        Assert.Single(vectors.Rank(problem,[lesson],body));
        Assert.Empty(vectors.Rank(problem,[lesson],["    return sum(purchases)"]));
        Assert.Empty(vectors.Rank(problem,[lesson with {After=[false,true]}],body));
        Assert.Empty(vectors.Rank(problem,[lesson,lesson,lesson,lesson],body));
        var errorOnly=lesson with {Change="-    raise RuntimeError('unknown')\n+    return None"};
        Assert.Empty(vectors.Rank(problem,[errorOnly],["    raise RuntimeError('unknown')"]));
        Assert.Throws<InvalidDataException>(()=>vectors.Validate(["different",lesson.Summary]));
        vectors.Vectors[RepositorySemanticIndex.Key(problem)]=[0,1];
        Assert.Empty(vectors.Rank(problem,[lesson],body));
    }

    [Fact]
    public void FollowsImportedAliasAndLocalCallWithoutGrantingUnrelatedDuplicates()
    {
        const string index="""
            abc:app/cart.py:1:from .cost import rate as quote
            abc:app/cart.py:2:def checkout(products):
            abc-app/cart.py-3-    return quote(products)
            abc:app/cost.py:1:def rate(products):
            abc-app/cost.py-2-    return total(products)
            abc:app/cost.py:4:def total(items):
            abc-app/cost.py-5-    return sum(items)
            abc:other/cost.py:1:def rate(items):
            abc-other/cost.py-2-    return 0
            abc:tests/cart.py:1:def checkout():
            abc-tests/cart.py-2-    return 0
            """;
        var sites=RepositorySymptoms.Locate(index,"Checkout fails.",out var edges);
        Assert.Contains(sites,s=>s.Name=="total");
        Assert.Contains(edges,e=>e.Caller.Name=="checkout" && e.Callee.Path=="app/cost.py");
        Assert.DoesNotContain(sites,s=>!s.Path.StartsWith("app/"));
    }

    private sealed class BrokenStream(bool stall) : Stream
    {
        private bool sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {
            if(!sent)
            {
                sent=true;
                var data="data: {\"type\":\"ping\"}\n\n"u8.ToArray();
                data.CopyTo(buffer);
                return data.Length;
            }
            if(stall)await Task.Delay(Timeout.Infinite,token);
            throw new HttpIOException(HttpRequestError.ResponseEnded,"disconnected");
        }
        public override bool CanRead=>true;
        public override bool CanSeek=>false;
        public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position { get=>throw new NotSupportedException(); set=>throw new NotSupportedException(); }
        public override void Flush(){}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
    private sealed class Handler(bool stall):HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage{Content=new StreamContent(new BrokenStream(stall))});
        }
    }
    [Theory]
    [InlineData(false,"transport_ResponseEnded")]
    [InlineData(true,"idle_timeout")]
    public async Task PreservesProgressWithoutResending(bool stall,string reason)
    {
        var handler=new Handler(stall);
        using var http=new HttpClient(handler);
        using var client=new HttpClientChatClient("https://example.invalid","token","test",new AnthropicMessagesFormat(),http)
            {StreamIdleTimeout=TimeSpan.FromMilliseconds(150)};
        var error=await Assert.ThrowsAnyAsync<Exception>(()=>client.GetResponseAsync([new ChatMessage(ChatRole.User,"hello")]));
        Assert.Equal(1,handler.Calls);
        Assert.Equal(1,error.Data["dougong.sse.payloadCount"]);
        Assert.Equal("stream",error.Data["dougong.sse.stage"]);
        Assert.Equal(reason,error.Data["dougong.sse.reason"]);
        Assert.IsType<long>(error.Data["dougong.sse.firstPayloadMs"]);
    }
}
