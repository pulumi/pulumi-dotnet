using System.Collections.Generic;
using System.Linq;
using Pulumi;
using Plain = Pulumi.Plain;
using Primitive = Pulumi.Primitive;
using PrimitiveRef = Pulumi.PrimitiveRef;
using RefRef = Pulumi.RefRef;

return await Deployment.RunAsync(() => 
{
    var prim = new Primitive.Resource("prim", new()
    {
        Boolean = false,
        Float = 2.17,
        Integer = -12,
        String = "Goodbye",
        NumberArray = new[]
        {
            0.0,
            1.0,
        },
        BooleanMap = 
        {
            { "my key", false },
            { "my.key", true },
            { "my-key", false },
            { "my_key", true },
            { "MY_KEY", false },
            { "myKey", true },
        },
    });

    var @ref = new PrimitiveRef.Resource("ref", new()
    {
        Data = new PrimitiveRef.Inputs.DataArgs
        {
            Boolean = false,
            Float = 2.17,
            Integer = -12,
            String = "Goodbye",
            BoolArray = new[]
            {
                false,
                true,
            },
            StringMap = 
            {
                { "my key", "one" },
                { "my.key", "two" },
                { "my-key", "three" },
                { "my_key", "four" },
                { "MY_KEY", "five" },
                { "myKey", "six" },
            },
        },
    });

    var rref = new RefRef.Resource("rref", new()
    {
        Data = new RefRef.Inputs.DataArgs
        {
            InnerData = new RefRef.Inputs.InnerDataArgs
            {
                Boolean = false,
                Float = -2.17,
                Integer = 123,
                String = "Goodbye",
                BoolArray = new() { },
                StringMap = 
                {
                    { "my key", "one" },
                    { "my.key", "two" },
                    { "my-key", "three" },
                    { "my_key", "four" },
                    { "MY_KEY", "five" },
                    { "myKey", "six" },
                },
            },
            Boolean = true,
            Float = 4.5,
            Integer = 1024,
            String = "Hello",
            BoolArray = new() { },
            StringMap = 
            {
                { "my key", "one" },
                { "my.key", "two" },
                { "my-key", "three" },
                { "my_key", "four" },
                { "MY_KEY", "five" },
                { "myKey", "six" },
            },
        },
    });

    var plains = new Plain.Resource("plains", new()
    {
        Data = new Plain.Inputs.DataArgs
        {
            InnerData = new Plain.Inputs.InnerDataArgs
            {
                Boolean = false,
                Float = 2.17,
                Integer = -12,
                String = "Goodbye",
                BoolArray = new()
                {
                    false,
                    true,
                },
                StringMap = 
                {
                    { "my key", "one" },
                    { "my.key", "two" },
                    { "my-key", "three" },
                    { "my_key", "four" },
                    { "MY_KEY", "five" },
                    { "myKey", "six" },
                },
            },
            Boolean = true,
            Float = 4.5,
            Integer = 1024,
            String = "Hello",
            BoolArray = new()
            {
                true,
                false,
            },
            StringMap = 
            {
                { "my key", "one" },
                { "my.key", "two" },
                { "my-key", "three" },
                { "my_key", "four" },
                { "MY_KEY", "five" },
                { "myKey", "six" },
            },
        },
        NonPlainData = new Plain.Inputs.DataArgs
        {
            InnerData = new Plain.Inputs.InnerDataArgs
            {
                Boolean = false,
                Float = 2.17,
                Integer = -12,
                String = "Goodbye",
                BoolArray = new()
                {
                    false,
                    true,
                },
                StringMap = 
                {
                    { "my key", "one" },
                    { "my.key", "two" },
                    { "my-key", "three" },
                    { "my_key", "four" },
                    { "MY_KEY", "five" },
                    { "myKey", "six" },
                },
            },
            Boolean = true,
            Float = 4.5,
            Integer = 1024,
            String = "Hello",
            BoolArray = new()
            {
                true,
                false,
            },
            StringMap = 
            {
                { "my key", "one" },
                { "my.key", "two" },
                { "my-key", "three" },
                { "my_key", "four" },
                { "MY_KEY", "five" },
                { "myKey", "six" },
            },
        },
    });

});

