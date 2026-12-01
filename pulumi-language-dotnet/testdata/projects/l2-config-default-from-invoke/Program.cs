using System.Collections.Generic;
using System.Linq;
using Pulumi;
using SimpleInvoke = Pulumi.SimpleInvoke;

return await Deployment.RunAsync(() => 
{
    var myInvokeResult = SimpleInvoke.MyInvoke.Invoke(new()
    {
        Value = "hello",
    });

    var config = new Config();
    var defaultFromInvoke = config.Get("defaultFromInvoke") is {} defaultFromInvokeConfigValue ? Output.Create(defaultFromInvokeConfigValue) : myInvokeResult.Apply(myInvokeResult => myInvokeResult.Result);
    return new Dictionary<string, object?>
    {
        ["result"] = defaultFromInvoke,
    };
});

