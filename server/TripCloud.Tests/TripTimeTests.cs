using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TripCloud.Tests;

public sealed partial class ApiTests
{
    private static async Task<long?> Edited(HttpClient c, string key)
    {
        var changes = (await c.GetFromJsonAsync<JsonElement>("sync")).GetProperty("changes");
        return changes.EnumerateArray().Single(x => S(x, "key") == key).GetProperty("editedAt").Deserialize<long?>();
    }

    [Fact]
    public async Task PrivateEditTimeAndLegacyBackfill()
    {
        var a = As(await Register());
        var now = clock.Now.ToUnixTimeSeconds();
        var yesterday = now - 86400;
        var key = Accounts.Digest("test");
        var file = JsonNode.Parse("""{"format":"trip-planner","version":6.1,"project":{"id":"test","days":[]}}""")!.AsObject();
        var url = $"sync/trip/{key}?baseRevision=0&operation={Guid.NewGuid()}&editedAt={yesterday}";
        (await a.PutAsync(url, new StringContent(file.ToJsonString(), System.Text.Encoding.UTF8,"application/json"))).EnsureSuccessStatusCode();
        await PutTrip(a,key,file,1);
        await PutTrip(a,key,file,2,trash:true);
        await PutTrip(a,key,file,3);
        Assert.Equal(yesterday,await Edited(a,key));
        file["project"]!["name"]="new";
        await PutTrip(a,key,file,4);
        Assert.Equal(now,await Edited(a,key));
        var styles = new { test = new { tripRevision=5,editedAtMs=yesterday*1000+999,implicitStyle=true }};
        (await a.PutAsync($"sync/settings/appearance?baseRevision=0&operation={Guid.NewGuid()}",new StringContent(JsonSerializer.Serialize(styles),System.Text.Encoding.UTF8,"application/json"))).EnsureSuccessStatusCode();
        using var scope=app.Services.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<Store>();
        db.Database.ExecuteSqlRaw("ALTER TABLE Documents DROP COLUMN EditedAt");
        TripTime.Install(db,scope.ServiceProvider.GetRequiredService<Vault>(),clock);
        Assert.Equal(yesterday,await Edited(a,key));
        file["project"]!["name"]="later";
        var next=$"sync/trip/{key}?baseRevision=5&operation={Guid.NewGuid()}&editedAt={now+99999}";
        (await a.PutAsync(next,new StringContent(file.ToJsonString(),System.Text.Encoding.UTF8,"application/json"))).EnsureSuccessStatusCode();
        Assert.Equal(now,await Edited(a,key));
        db.Database.ExecuteSqlRaw("ALTER TABLE Documents DROP COLUMN EditedAt");
        TripTime.Install(db,scope.ServiceProvider.GetRequiredService<Vault>(),clock);
        Assert.Null(await Edited(a,key));
    }

    [Fact]
    public async Task SharedEditTimeSurvivesStop()
    {
        var s=await BeginShare();
        clock.Now=clock.Now.AddHours(1);
        var expected=clock.Now.ToUnixTimeSeconds();
        await Save(s,s.B,s.Item(0,1),s.D(0),new{notes="changed"});
        Assert.Equal(expected,N((await Call(s.B,s.Root+"snapshot")).GetProperty("share"),"editedAt"));
        clock.Now=clock.Now.AddHours(1);
        await Call(s.A,s.Root+"end",new{action="stop"});
        Assert.Equal(expected,await Edited(s.A,s.Key));
    }
}
