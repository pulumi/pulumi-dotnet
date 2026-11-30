using System.Collections.Generic;
using System.Linq;
using Pulumi;
using SimpleInvoke = Pulumi.SimpleInvoke;

return await Deployment.RunAsync(() => 
{
    var provider = new SimpleInvoke.Provider("provider");

    var parent = new SimpleInvoke.StringResource("parent", new()
    {
        Text = "parent",
    }, new CustomResourceOptions
    {
        Provider = provider,
    });

    // This should inherit the explicit provider from parent.
    var child = new SimpleInvoke.StringResource("child", new()
    {
        Text = "child",
    }, new CustomResourceOptions
    {
        Parent = parent,
    });

    // This should use the explicit provider of parent.
    var parentData = SimpleInvoke.MyInvoke.Invoke(new()
    {
        Value = "parent",
    }, new() {
        Parent = parent,
    });

    // This should use the explicit provider that child inherited from parent.
    var childData = SimpleInvoke.MyInvoke.Invoke(new()
    {
        Value = "child",
    }, new() {
        Parent = child,
    });

    return new Dictionary<string, object?>
    {
        ["parentResult"] = parentData.Apply(myInvokeResult => myInvokeResult.Result),
        ["childResult"] = childData.Apply(myInvokeResult => myInvokeResult.Result),
    };
});

