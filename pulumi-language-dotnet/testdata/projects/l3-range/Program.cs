using System.Collections.Generic;
using System.Linq;
using Pulumi;
using Nestedobject = Pulumi.Nestedobject;

return await Deployment.RunAsync(() => 
{
    var config = new Config();
    var numItems = config.RequireInt32("numItems");
    var itemList = config.RequireObject<string[]>("itemList");
    var itemMap = config.RequireObject<Dictionary<string, string>>("itemMap");
    var createBool = config.RequireBoolean("createBool");
    var numResource = new List<Nestedobject.Target>();
    for (var rangeIndex = 0; rangeIndex < numItems; rangeIndex++)
    {
        var range = new { Value = rangeIndex };
        numResource.Add(new Nestedobject.Target($"numResource-{range.Value}", new()
        {
            Name = $"num-{range.Value}",
        }));
    }
    var listResource = new List<Nestedobject.Target>();
    foreach (var range in itemList.Select((v, k) => new { Key = k, Value = v }))
    {
        listResource.Add(new Nestedobject.Target($"listResource-{range.Key}", new()
        {
            Name = $"{range.Key}:{range.Value}",
        }));
    }
    var mapResource = new List<Nestedobject.Target>();
    foreach (var range in itemMap.Select(pair => new { pair.Key, pair.Value }))
    {
        mapResource.Add(new Nestedobject.Target($"mapResource-{range.Key}", new()
        {
            Name = $"{range.Key}={range.Value}",
        }));
    }
    var boolResource = new List<Nestedobject.Target>();
    if (createBool)
    {
        var range = new { Value = 0 };
        boolResource.Add(new Nestedobject.Target("boolResource", new()
        {
            Name = "bool-resource",
        }));
    }
});

