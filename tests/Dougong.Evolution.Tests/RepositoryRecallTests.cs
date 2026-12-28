namespace Dougong.Evolution.Tests;

/// <summary>Independent retrieval controls. Every query competes against the same distractors.
/// Expectations use physical file and declaration identity before graph expansion.</summary>
public sealed class RepositoryRecallTests
{
    private static readonly (string Path,string Declaration,string Body,string Query)[] Cases=[
        ("app/orders.py","def reserve_seats(event, count):","return event.take(count)","Reserving seats breaks on large events."),
        ("app/payments.py","def reserve_cash(wallet, count):","return wallet.freeze(count)","Cash reservation fails when the wallet is frozen."),
        ("app/catalog.py","def publish_entry(item):","raise Exception('publication window elapsed')","Queue reports \"publication window elapsed\"."),
        ("app/ledger.js","export function reconcileInvoices(rows) {","return rows.filter(active);","Reconcile invoices for active accounts."),
        ("app/policy.py","class AccessPolicy:","def permits(self, subject): pass","Access policy ignores the subject."),
        ("app/router.py","def dispatch(\n    route,\n    retries,\n):","return forward(route, retries)","Dispatch route retries are lost."),
        ("app/warehouse.py","def allocate(bins):","return bins.pop()","Warehouse allocation chooses an incorrect bin."),
        ("app/scheduling.py","def allocate(slots):","return slots.pop()","Scheduling allocation loses slots."),
        ("app/monitor.py","def inspect_batch(events):","return sorted(enumerate(events))","Inspecting an event batch loses ordering."),
        ("app/images/project.py","def project(frame):","return frame.scale()","Project image frames at preview size."),
        ("app/assets/project.py","def project(cost):","return cost.round()","Project asset cost for next month."),
        ("app/quotes.py","def estimate(rows):","'''Compute freight surcharge for oversized packages.'''","Oversized freight surcharge is incorrect."),
        ("app/alerts.js","const sendAlert = (phone) => {","return notify(phone);","Sending an alert fails for international phones."),
        ("app/stock.py","def refresh_inventory(rows):","return rows","Inventory refresh silently discards rows."),
        ("app/feeds.py","async def consume(messages):","return tuple(messages)","Consume messages from disconnected feeds."),
        ("app/archive.py","def unpack(blob):","return blob.decode('utf8')","Unpacking a blob fails.")
    ];

    private static string Fixture(bool reverse)
    {
        var files=Cases.Select(c=>(c.Path,Source:c.Declaration+"\n    "+c.Body))
            .Append(("tests/bait.py","def reserve_seats():\n    raise Exception('publication window elapsed')"))
            .Append(("vendor/other.py","def allocate(slots):\n    return slots"))
            .Append(("app/examples_test.py","def project(cost):\n    return cost"));
        if(reverse)files=files.Reverse();
        return string.Join("\n",files.SelectMany(c=>c.Item2.Split('\n').Select((line,i)=>$"abc:{c.Item1}:{i+1}:{line}")));
    }

    [Fact]
    public void RecallAtThreeAndTopOneAreStableWithCompetingDeclarations()
    {
        var source=Fixture(false);
        var reversed=Fixture(true);
        var index=new RepositoryDeclarationIndex(source);
        Assert.Equal(Cases.Length,index.Documents.Count);
        var misses=new List<string>();
        var first=0;
        foreach(var c in Cases)
        {
            var symbol=c.Declaration.Split('(')[0].Split('=')[0].Trim().Split(' ')[^1].TrimEnd(':');
            var expected=new RepositoryUpstream.Site(c.Path,1,symbol);
            var ranked=RepositorySymptoms.Rank(index,c.Query);
            var sites=RepositorySymptoms.Locate(source,c.Query);
            Assert.Equal(sites,RepositorySymptoms.Locate(reversed,c.Query));
            Assert.InRange(sites.Length,1,3);
            if(!ranked.Take(3).Any(h=>h.Site==expected) || !sites.Contains(expected))misses.Add(c.Path);
            if(sites[0]==expected)first++;
        }
        Assert.True(misses.Count==0,string.Join(", ",misses));
        Assert.InRange(first,14,Cases.Length);
    }

    [Theory]
    [InlineData("Turbine vibration threshold exceeded")]
    [InlineData("Unrelated geospatial coordinates")]
    [InlineData("the and with")]
    public void NoUnrelatedScope(string query) =>
        Assert.Throws<InvalidDataException>(()=>RepositorySymptoms.Locate(Fixture(false),query));
}
