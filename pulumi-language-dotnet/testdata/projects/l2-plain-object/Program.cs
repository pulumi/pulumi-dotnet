using System.Collections.Generic;
using System.Linq;
using Pulumi;
using Plainobject = Pulumi.Plainobject;

return await Deployment.RunAsync(() => 
{
    var res = new Plainobject.Resource("res", new()
    {
        NonPlainData = new Plainobject.Inputs.DataArgs
        {
            Optional = new Plainobject.Inputs.InnerArgs
            {
                Value = "non-plain optional",
            },
            Required = new Plainobject.Inputs.InnerArgs
            {
                Value = "non-plain required",
            },
        },
        OptionalData = new Plainobject.Inputs.DataArgs
        {
            Optional = new Plainobject.Inputs.InnerArgs
            {
                Value = "optional optional",
            },
            Required = new Plainobject.Inputs.InnerArgs
            {
                Value = "optional required",
            },
        },
        RequiredData = new Plainobject.Inputs.DataArgs
        {
            Optional = new Plainobject.Inputs.InnerArgs
            {
                Value = "required optional",
            },
            Required = new Plainobject.Inputs.InnerArgs
            {
                Value = "required required",
            },
        },
        DataList = new()
        {
            new Plainobject.Inputs.DataArgs
            {
                Optional = new Plainobject.Inputs.InnerArgs
                {
                    Value = "list optional",
                },
                Required = new Plainobject.Inputs.InnerArgs
                {
                    Value = "list required",
                },
            },
        },
        DataMap = 
        {
            { "key", new Plainobject.Inputs.DataArgs
            {
                Optional = new Plainobject.Inputs.InnerArgs
                {
                    Value = "map optional",
                },
                Required = new Plainobject.Inputs.InnerArgs
                {
                    Value = "map required",
                },
            } },
        },
    });

});

