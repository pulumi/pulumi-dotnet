using System.Collections.Generic;
using System.Linq;
using Pulumi;
using Objectref = Pulumi.Objectref;

return await Deployment.RunAsync(() => 
{
    var widget = new Objectref.ReferencingFirst.Widget("widget", new()
    {
        Settings = new Objectref.ReferencingFirst.Inputs.WidgetSettingsArgs
        {
            Name = "widget",
        },
    });

    var gadget = new Objectref.ReferencingFirst.Gadget("gadget", new()
    {
        WidgetRef = new Objectref.ReferencingFirst.Inputs.WidgetRefArgs
        {
            Widget = widget,
        },
    });

    var alpha = new Objectref.ReferencedFirst.Alpha("alpha", new()
    {
        Settings = new Objectref.ReferencedFirst.Inputs.AlphaSettingsArgs
        {
            Name = "alpha",
        },
    });

    var beta = new Objectref.ReferencedFirst.Beta("beta", new()
    {
        AlphaRef = new Objectref.ReferencedFirst.Inputs.AlphaRefArgs
        {
            Alpha = alpha,
        },
    });

});

