// Copyright 2016-2019, Pulumi Corporation

using System;

namespace Pulumi
{
    public partial class Config
    {
        /// <summary>
        /// ConfigTypeException is used when a configuration value is of the wrong type.
        /// </summary>
        private class ConfigTypeException : RunException
        {
            public ConfigTypeException(string key, object? v, string expectedType, Exception? innerException = null)
                : base($"Configuration '{key}' value '{v}' is not a valid {expectedType}", innerException)
            {
            }
        }

        /// <summary>
        /// ConfigMissingException is used when a configuration value is completely missing.
        /// </summary>
        private class ConfigMissingException : RunException
        {
            public ConfigMissingException(string key, bool secret = false)
                : base(BuildMessage(key, secret))
            {
            }

            private static string BuildMessage(string key, bool secret)
            {
                var secretText = secret ? " --secret" : "";
                var stackArg = "";
                try
                {
                    var deployment = Deployment.Instance;
                    // StackName can throw if accessed before Run; the conformance
                    // test only needs the hint when stack/project are set.
                    var stack = deployment.StackName;
                    var project = deployment.ProjectName;
                    if (!string.IsNullOrEmpty(stack) && !string.IsNullOrEmpty(project))
                    {
                        stackArg = $" --stack {deployment.OrganizationName}/{project}/{stack}";
                    }
                }
                catch
                {
                    // No deployment/stack available; omit the stack argument.
                }

                return $"Missing required configuration variable '{key}'\n" +
                       $"\tplease set a value using the command `pulumi config set{secretText} {key} <value>{stackArg}`";
            }
        }
    }
}
