// Copyright 2016-2025, Pulumi Corporation

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Pulumi.Serialization;
using Pulumi.Testing;
using Pulumirpc;

namespace Pulumi
{
    public partial class Deployment
    {
        private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _registeredPackages = new();

        private async Task<PrepareResult> PrepareResourceAsync(
            string label, Resource res, bool custom, bool remote,
            ResourceArgs args,
            ResourceOptions options,
            bool read,
            RegisterPackageRequest? registerPackageRequest = null)
        {
            // Before we can proceed, all our dependencies must be finished.
            var type = res.GetResourceType();
            var name = res.GetResourceName();

            LogExcessive($"Gathering explicit dependencies: t={type}, name={name}, custom={custom}, remote={remote}");
            var explicitDirectDependencies = new HashSet<Resource>(
                await GatherExplicitDependenciesAsync(options.DependsOn).ConfigureAwait(false));
            LogExcessive($"Gathered explicit dependencies: t={type}, name={name}, custom={custom}, remote={remote}");

            // Serialize out all our props to their final values.  In doing so, we'll also collect all
            // the Resources pointed to by any Dependency objects we encounter, adding them to 'propertyDependencies'.
            LogExcessive($"Serializing properties: t={type}, name={name}, custom={custom}, remote={remote}");
            var dictionary = await args.ToDictionaryAsync().ConfigureAwait(false);
            var keepResources = await MonitorSupportsResourceReferences().ConfigureAwait(false);
            var keepOutputValues = remote && await MonitorSupportsOutputValues().ConfigureAwait(false);
            // When remote is true (and the monitor supports resource references), exclude resource references
            // from `propertyToDirectDependencies`. This way, component providers creating outputs for component
            // inputs based on "propertyDependencies" won't create outputs for properties that only contain
            // resource references.
            var excludeResourceReferencesFromDependencies = remote && keepResources;
            var (serializedProps, propertyToDirectDependencies) =
                await SerializeResourcePropertiesAsync(
                        label,
                        dictionary,
                        custom,
                        keepResources,
                        keepOutputValues,
                        excludeResourceReferencesFromDependencies).ConfigureAwait(false);
            LogExcessive($"Serialized properties: t={type}, name={name}, custom={custom}, remote={remote}");

            // Wait for the parent to complete.
            // If no parent was provided, parent to the root resource.
            LogExcessive($"Getting parent urn: t={type}, name={name}, custom={custom}, remote={remote}");
            var parentUrn = options.Parent != null
                ? await options.Parent.Urn.GetValueAsync(whenUnknown: default!).ConfigureAwait(false)
                : await GetRootResourceAsync(type).ConfigureAwait(false);
            LogExcessive($"Got parent urn: t={type}, name={name}, custom={custom}, remote={remote}");

            string? providerRef = null;
            if (custom)
            {
                var customOpts = options as CustomResourceOptions;
                providerRef = await ProviderResource.RegisterAsync(customOpts?.Provider).ConfigureAwait(false);

                // Note: because of the hard distinction between custom and
                // component resources, we don't fully mirror the behavior found
                // in other SDKs. Because custom resources are passed with
                // CustomResourceOptions, there is no Providers list. This makes
                // it nonsensical to find a candidate for Provider in Providers.

                if (providerRef == null)
                {
                    var t = res.GetResourceType();
                    var parentRef = customOpts?.Parent?.GetProvider(t);
                    providerRef = await ProviderResource.RegisterAsync(parentRef).ConfigureAwait(false);
                }
            }

            var providerRefs = new Dictionary<string, string>();
            if (remote && options is ComponentResourceOptions componentOpts)
            {
                if (componentOpts.Provider != null)
                {
                    var duplicate = false;
                    foreach (var p in componentOpts.Providers)
                    {
                        if (p.Package == componentOpts.Provider.Package)
                        {
                            duplicate = true;
                            await _logger.WarnAsync(
                                $"Conflict between provider and providers field for package '{p.Package}'. " +
                                "This behavior is depreciated, and will turn into an error July 2022. " +
                                "For more information, see https://github.com/pulumi/pulumi/issues/8799.", res)
                                .ConfigureAwait(false);
                        }
                    }
                    if (!duplicate)
                    {
                        componentOpts.Providers.Add(componentOpts.Provider);
                    }
                }

                foreach (var provider in componentOpts.Providers)
                {
                    var pref = await ProviderResource.RegisterAsync(provider).ConfigureAwait(false);
                    if (pref != null)
                    {
                        providerRefs.Add(provider.Package, pref);
                    }
                }
            }

            // Collect the URNs for explicit/implicit dependencies for the engine so that it can understand
            // the dependency graph and optimize operations accordingly.

            // The list of all dependencies (implicit or explicit).
            var allDirectDependencies = new HashSet<Resource>(explicitDirectDependencies);

            var allDirectDependencyUrns = await GetAllTransitivelyReferencedResourceUrnsAsync(explicitDirectDependencies).ConfigureAwait(false);
            var propertyToDirectDependencyUrns = new Dictionary<string, HashSet<string>>();

            foreach (var (propertyName, directDependencies) in propertyToDirectDependencies)
            {
                allDirectDependencies.AddRange(directDependencies);

                var urns = await GetAllTransitivelyReferencedResourceUrnsAsync(directDependencies).ConfigureAwait(false);
                allDirectDependencyUrns.AddRange(urns);
                propertyToDirectDependencyUrns[propertyName] = urns;
            }

            var resourceMonitorSupportsAliasSpecs = await MonitorSupportsAliasSpecs().ConfigureAwait(false);
            var aliases = await PrepareAliases(res, options, resourceMonitorSupportsAliasSpecs).ConfigureAwait(false);

            var transforms = new List<Pulumirpc.Callback>();
            if (options.ResourceTransforms.Count > 0)
            {
                var resourceMonitorSupportsTransforms = await MonitorSupportsTransforms().ConfigureAwait(false);
                if (!resourceMonitorSupportsTransforms)
                {
                    throw new InvalidOperationException("The Pulumi CLI does not support resource transforms. Please update the Pulumi CLI.");
                }

                var callbacks = await this.GetCallbacksAsync(CancellationToken.None).ConfigureAwait(false);

                foreach (var t in options.ResourceTransforms)
                {
                    var callback = await AllocateTransform(callbacks.Callbacks, t).ConfigureAwait(false);
                    if (Monitor is MockMonitor mockMonitor)
                    {
                        mockMonitor.RecordTransformCallback(callback.Token, t);
                    }
                    transforms.Add(callback);
                }
            }

            var stateMigrations = new List<Pulumirpc.Callback>();
            // ReadResource uses the same preparation path, but only registrations send migration callbacks.
            if (!read && options.StateMigrations.Count > 0)
            {
                var callbacks = await this.GetCallbacksAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (var migration in options.StateMigrations)
                {
                    stateMigrations.Add(await AllocateStateMigration(callbacks.Callbacks, migration).ConfigureAwait(false));
                }
            }

            LogExcessive($"Checking whether hooks must be prepared: t={type}, name={name}");
            var hooks = new Pulumirpc.RegisterResourceRequest.Types.ResourceHooksBinding();
            if (!options.Hooks.IsEmpty)
            {
                LogExcessive($"Preparing hooks: t={type}, name={name}");
                var callbacks = await this.GetCallbacksAsync(CancellationToken.None).ConfigureAwait(false);
                hooks = await PrepareHooks(callbacks.Callbacks, options.Hooks).ConfigureAwait(false);
                LogExcessive($"Prepared hooks: t={type}, name={name}");
            }

            string? packageRef = null;
            if (registerPackageRequest != null)
            {
                packageRef = await ResolvePackageRef(registerPackageRequest).ConfigureAwait(false);
            }

            return new PrepareResult(
                serializedProps,
                parentUrn ?? "",
                providerRef ?? "",
                providerRefs,
                allDirectDependencyUrns,
                propertyToDirectDependencyUrns,
                aliases,
                resourceMonitorSupportsAliasSpecs,
                transforms,
                stateMigrations,
                hooks,
                packageRef);

            void LogExcessive(string message)
            {
                if (_excessiveDebugOutput)
                    Log.Debug(message);
            }
        }

        private static Pulumirpc.RegisterPackageRequest CreateRegisterPackageRequest(RegisterPackageRequest request)
        {
            var registerPackageRequest = new Pulumirpc.RegisterPackageRequest
            {
                Name = request.Name,
                Version = request.Version,
                DownloadUrl = request.DownloadUrl,
            };

            foreach (var pair in request.Checksums)
            {
                registerPackageRequest.Checksums.Add(pair.Key, ByteString.CopyFrom(pair.Value));
            }

            if (request.Parameterization != null)
            {
                registerPackageRequest.Parameterization = new Pulumirpc.Parameterization
                {
                    Name = request.Parameterization.Name,
                    Version = request.Parameterization.Version,
                    Value = ByteString.CopyFrom(request.Parameterization.Value),
                };
            }

            if (request.Extension != null)
            {
                registerPackageRequest.Extension = new Pulumirpc.Parameterization
                {
                    Name = request.Extension.Name,
                    Version = request.Extension.Version,
                    Value = ByteString.CopyFrom(request.Extension.Value),
                };
            }

            return registerPackageRequest;
        }

        private static async Task<Pulumirpc.Callback> AllocateTransform(Callbacks callbacks, ResourceTransform transform)
        {
            var wrapper = new Callback(async (message, token) =>
            {
                var request = Serialization.Protobuf.Parse<Pulumirpc.TransformRequest>(message);

                var props = ImmutableDictionary.CreateBuilder<string, object?>();
                foreach (var kv in request.Properties.Fields)
                {
                    var outputData = Serialization.Deserializer.Deserialize(kv.Value);
                    // The data from the engine will include output values, which will be deserialized
                    // into instances of `Output<T>`, which will track whether the value is known,
                    // is secret, and dependencies. We can ignore those values on outputData.
                    props.Add(kv.Key, outputData.Value);
                }

                ResourceOptions opts;
                // Copy all the options from the request
                if (request.Custom)
                {
                    var copts = new CustomResourceOptions();
                    copts.DeleteBeforeReplace = request.Options.DeleteBeforeReplace;
                    copts.AdditionalSecretOutputs = request.Options.AdditionalSecretOutputs.ToList();
                    opts = copts;
                }
                else
                {
                    var copts = new ComponentResourceOptions();
                    copts.Providers = request.Options.Providers.Select(p => (ProviderResource)new DependencyProviderResource(p.Value)).ToList();
                    opts = copts;
                }
                opts.Aliases = request.Options.Aliases.Select(a => (Input<Alias>)Alias.Deserialize(a)).ToList();
                opts.CustomTimeouts = request.Options.CustomTimeouts != null
                    ? CustomTimeouts.Deserialize(request.Options.CustomTimeouts)
                    : null;
                opts.DeletedWith = request.Options.DeletedWith == "" ? null : new DependencyResource(request.Options.DeletedWith);
                opts.ReplaceWith = request.Options.ReplaceWith.Select(u => (Resource)new DependencyResource(u)).ToList();
                opts.DependsOn = request.Options.DependsOn.Select(u => (Resource)new DependencyResource(u)).ToList();
                opts.IgnoreChanges = request.Options.IgnoreChanges.ToList();
                opts.Parent = request.Parent == "" ? null : new DependencyResource(request.Parent);
                opts.PluginDownloadURL = request.Options.PluginDownloadUrl == "" ? null : request.Options.PluginDownloadUrl;
                opts.Protect = request.Options.HasProtect ? request.Options.Protect : null;
                opts.Provider = request.Options.Provider == "" ? null : new DependencyProviderResource(request.Options.Provider);
                opts.ReplaceOnChanges = request.Options.ReplaceOnChanges.ToList();
                opts.RetainOnDelete = request.Options.RetainOnDelete ? request.Options.RetainOnDelete : null;
                opts.Version = request.Options.Version;
                opts.Hooks = ResourceHookUtilities.ResourceHookBindingFromProto(request.Options.Hooks) ?? new ResourceHookBinding();
                opts.HideDiffs = request.Options.HideDiff.ToList();
                if (request.Options.ReplacementTrigger != null)
                {
                    var deserialized = Serialization.Deserializer.Deserialize(request.Options.ReplacementTrigger);
                    if (deserialized.Value != null)
                    {
                        opts.ReplacementTrigger = deserialized.Value;
                    }
                }

                var args = new ResourceTransformArgs(
                    request.Name,
                    request.Type,
                    request.Custom,
                    props.ToImmutable(),
                    opts);

                var result = await transform(args, token).ConfigureAwait(false);

                var response = new Pulumirpc.TransformResponse();
                if (result != null)
                {
                    var serializer = new Serializer(excessiveDebugOutput: false);
                    var serialized = await serializer.SerializeAsync("Args", result.Value.Args,
                        keepResources: true, keepOutputValues: true).ConfigureAwait(false);
                    response.Properties = Serializer.CreateStruct((ImmutableDictionary<string, object?>)serialized!);

                    // Copy the options back
                    var aliases = new List<Pulumirpc.Alias>();
                    foreach (var alias in result.Value.Options.Aliases)
                    {
                        var defaultAliasWhenUnknown = new Alias();
                        var resolvedAlias = await alias.ToOutput().GetValueAsync(whenUnknown: defaultAliasWhenUnknown).ConfigureAwait(false);
                        if (ReferenceEquals(resolvedAlias, defaultAliasWhenUnknown))
                        {
                            // alias contains unknowns, skip it.
                            continue;
                        }
                        aliases.Add(await resolvedAlias.SerializeAsync().ConfigureAwait(false));
                    }

                    response.Options = new Pulumirpc.TransformResourceOptions();
                    response.Options.Aliases.AddRange(aliases);
                    response.Options.CustomTimeouts = result.Value.Options.CustomTimeouts == null ? null : result.Value.Options.CustomTimeouts.Serialize();
                    response.Options.DeletedWith = result.Value.Options.DeletedWith == null ? "" : await result.Value.Options.DeletedWith.Urn.GetValueAsync("").ConfigureAwait(false);
                    await foreach (var dep in result.Value.Options.ReplaceWith)
                    {
                        if (dep == null)
                        {
                            continue;
                        }

                        var res = await dep.ToOutput().GetValueAsync(null!).ConfigureAwait(false);
                        if (res == null)
                        {
                            continue;
                        }

                        var urn = await res.Urn.GetValueAsync("").ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(urn))
                        {
                            response.Options.ReplaceWith.Add(urn);
                        }
                    }
                    await foreach (var dep in result.Value.Options.DependsOn)
                    {
                        if (dep == null)
                        {
                            continue;
                        }

                        var res = await dep.ToOutput().GetValueAsync(null!).ConfigureAwait(false);
                        if (res == null)
                        {
                            continue;
                        }

                        var urn = await res.Urn.GetValueAsync("").ConfigureAwait(false);
                        response.Options.DependsOn.Add(urn);
                    }
                    response.Options.IgnoreChanges.AddRange(result.Value.Options.IgnoreChanges);
                    response.Options.PluginDownloadUrl = result.Value.Options.PluginDownloadURL ?? "";
                    if (result.Value.Options.Protect != null)
                    {
                        response.Options.Protect = result.Value.Options.Protect.Value;
                    }
                    response.Options.Provider = result.Value.Options.Provider == null ? "" : await result.Value.Options.Provider.Ref.ConfigureAwait(false);
                    response.Options.ReplaceOnChanges.AddRange(result.Value.Options.ReplaceOnChanges);
                    if (result.Value.Options.RetainOnDelete != null)
                    {
                        response.Options.RetainOnDelete = result.Value.Options.RetainOnDelete.Value;
                    }
                    response.Options.Version = result.Value.Options.Version;
                    if (result.Value.Options.ReplacementTrigger != null)
                    {
                        var replacementTriggerSerializer = new Serializer(excessiveDebugOutput: false);
                        var replacementTriggerSerialized = await replacementTriggerSerializer.SerializeAsync("ReplacementTrigger", result.Value.Options.ReplacementTrigger,
                            keepResources: true, keepOutputValues: true).ConfigureAwait(false);
                        if (replacementTriggerSerialized != null)
                        {
                            response.Options.ReplacementTrigger = Serializer.CreateValue(replacementTriggerSerialized);
                        }
                    }

                    if (result.Value.Options is CustomResourceOptions customOptions)
                    {
                        if (customOptions.DeleteBeforeReplace != null)
                        {
                            response.Options.DeleteBeforeReplace = customOptions.DeleteBeforeReplace.Value;
                        }
                        response.Options.AdditionalSecretOutputs.AddRange(customOptions.AdditionalSecretOutputs);
                    }
                    if (result.Value.Options is ComponentResourceOptions componentOptions)
                    {
                        foreach (var provider in componentOptions.Providers)
                        {
                            response.Options.Providers.Add(provider.Package, await provider.Ref.ConfigureAwait(false));
                        }
                    }
                    if (!result.Value.Options.Hooks.IsEmpty)
                    {
                        response.Options.Hooks = await PrepareHooks(callbacks, result.Value.Options.Hooks).ConfigureAwait(false);
                    }
                }
                return response;
            });
            return await callbacks.AllocateCallback(wrapper);
        }

        private static async Task<Pulumirpc.Callback> AllocateInvokeTransform(Callbacks callbacks, InvokeTransform transform)
        {
            var wrapper = new Callback(async (message, token) =>
            {
                var request = Serialization.Protobuf.Parse<Pulumirpc.TransformInvokeRequest>(message);

                var requestArgs = ImmutableDictionary.CreateBuilder<string, object?>();
                foreach (var kv in request.Args.Fields)
                {
                    var outputData = Serialization.Deserializer.Deserialize(kv.Value);
                    // The data from the engine will include output values, which will be deserialized
                    // into instances of `Output<T>`, which will track whether the value is known,
                    // is secret, and dependencies. We can ignore those values on outputData.
                    requestArgs.Add(kv.Key, outputData.Value);
                }

                InvokeOptions opts = new InvokeOptions();
                opts.Provider = request.Options.Provider == "" ? null : new DependencyProviderResource(request.Options.Provider);
                opts.Version = request.Options.Version;
                opts.PluginDownloadURL = request.Options.PluginDownloadUrl;

                var args = new InvokeTransformArgs(request.Token, requestArgs.ToImmutable(), opts);
                var result = await transform(args, token).ConfigureAwait(false);

                var response = new Pulumirpc.TransformInvokeResponse();
                if (result != null)
                {
                    var serializer = new Serializer(excessiveDebugOutput: false);
                    var serialized = await serializer.SerializeAsync("Args", result.Value.Args,
                        keepResources: true, keepOutputValues: true).ConfigureAwait(false);
                    response.Args = Serializer.CreateStruct((ImmutableDictionary<string, object?>)serialized!);

                    response.Options = new Pulumirpc.TransformInvokeOptions();
                    response.Options.Provider = result.Value.Options.Provider == null ? "" : await result.Value.Options.Provider.Ref.ConfigureAwait(false);
                    response.Options.Version = result.Value.Options.Version;
                    response.Options.PluginDownloadUrl = result.Value.Options.PluginDownloadURL ?? "";
                }
                return response;
            });
            return await callbacks.AllocateCallback(wrapper);
        }

        /// <summary>
        /// Prepares a set of <see cref="ResourceHookBinding"/>s for transmission as part of a resource registration by
        /// serializing their names into a <see cref="Pulumirpc.RegisterResourceRequest.Types.ResourceHooksBinding"/>.
        /// </summary>
        private static async Task<Pulumirpc.RegisterResourceRequest.Types.ResourceHooksBinding> PrepareHooks(Callbacks callbacks, ResourceHookBinding hooks)
        {
            var binding = new Pulumirpc.RegisterResourceRequest.Types.ResourceHooksBinding();

            static Task<string[]> prepareResourceHooks(List<ResourceHook> hooksOfType)
              => Task.WhenAll(hooksOfType.Select(async hook =>
                  {
                      await hook._registered;
                      return hook.Name;
                  }));

            static async Task<string[]> prepareErrorHooks(List<ErrorHook> hooksOfType)
              => await Task.WhenAll(hooksOfType.Select(async hook =>
                  {
                      await hook._registered;
                      return hook.Name;
                  }));

            binding.BeforeCreate.AddRange(await prepareResourceHooks(hooks.BeforeCreate));
            binding.AfterCreate.AddRange(await prepareResourceHooks(hooks.AfterCreate));
            binding.BeforeUpdate.AddRange(await prepareResourceHooks(hooks.BeforeUpdate));
            binding.AfterUpdate.AddRange(await prepareResourceHooks(hooks.AfterUpdate));
            binding.BeforeDelete.AddRange(await prepareResourceHooks(hooks.BeforeDelete));
            binding.AfterDelete.AddRange(await prepareResourceHooks(hooks.AfterDelete));
            binding.OnError.AddRange(await prepareErrorHooks(hooks.OnError));

            return binding;
        }

        static async Task<T> Resolve<T>(Input<T>? input, T whenUnknown)
        {
            return input == null
                ? whenUnknown
                : await input.ToOutput().GetValueAsync(whenUnknown).ConfigureAwait(false);
        }

        private async Task<string?> ResolvePackageRef(RegisterPackageRequest registerPackageRequest)
        {
            var key = PackageRefCacheKey(registerPackageRequest);
            if (_registeredPackages.TryGetValue(key, out var packagResolver))
            {
                return await packagResolver.Value;
            }

            if (!await MonitorSupportsParameterization().ConfigureAwait(false))
            {
                throw new InvalidOperationException("The Pulumi CLI does not support parameterization. Please update the Pulumi CLI.");
            }

            async Task<string?> CreateResolver()
            {
                try
                {
                    var request = CreateRegisterPackageRequest(registerPackageRequest);
                    var response = await this.Monitor.RegisterPackageAsync(request).ConfigureAwait(false);
                    return response.Ref;
                }
                catch
                {
                    if (registerPackageRequest.Parameterization != null || registerPackageRequest.Extension != null)
                    {
                        throw;
                    }

                    return null;
                }
            }

            var resolver = _registeredPackages.AddOrUpdate(
                key,
                _ => new Lazy<Task<string?>>(CreateResolver),
                (_, _) => new Lazy<Task<string?>>(CreateResolver));

            return await resolver.Value;
        }

        private static string PackageRefCacheKey(RegisterPackageRequest request)
        {
            // Parameterization (replacement) and Extension are mutually exclusive; key off whichever is set.
            var parameterization = request.Parameterization ?? request.Extension;
            var parameterizationKey = parameterization == null
                ? ""
                : $"{parameterization.Name}\0{parameterization.Version}\0" +
                  global::System.Convert.ToBase64String(parameterization.Value);
            return string.Join("\0", request.Name, request.Version, request.DownloadUrl, parameterizationKey);
        }

        private static async Task<List<Pulumirpc.Alias>> PrepareAliases(
            Resource resource,
            ResourceOptions options,
            bool resourceMonitorSupportsAliasSpec)
        {
            var aliases = new List<Pulumirpc.Alias>();
            if (resourceMonitorSupportsAliasSpec)
            {
                // map each alias in the options to its corresponding Alias proto definition.
                foreach (var alias in options.Aliases)
                {
                    var defaultAliasWhenUnknown = new Alias();
                    var resolvedAlias = await alias.ToOutput().GetValueAsync(whenUnknown: defaultAliasWhenUnknown).ConfigureAwait(false);
                    if (ReferenceEquals(resolvedAlias, defaultAliasWhenUnknown))
                    {
                        // alias contains unknowns, skip it.
                        continue;
                    }

                    aliases.Add(await resolvedAlias.SerializeAsync().ConfigureAwait(false));
                }
            }
            else
            {
                // If the engine does not support alias specs, we fall back to the old behavior of
                // collapsing all aliases into urns.
                var uniqueAliases = new HashSet<string>();
                var allAliases = AllAliases(
                    options.Aliases,
                    resource.GetResourceName(),
                    resource.GetResourceType(),
                    options.Parent);
                foreach (var aliasUrn in allAliases)
                {
                    var aliasValue = await Resolve(aliasUrn, "").ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(aliasValue) && uniqueAliases.Add(aliasValue))
                    {
                        aliases.Add(new Pulumirpc.Alias
                        {
                            Urn = aliasValue
                        });
                    }
                }
            }

            return aliases;
        }

        /// <summary>
        /// <see cref="AllAliases"/> makes a copy of the aliases array, and add to it any
        /// implicit aliases inherited from its parent. If there are N child aliases, and
        /// M parent aliases, there will be (M+1)*(N+1)-1 total aliases, or, as calculated
        /// in the logic below, N+(M*(1+N)).
        /// </summary>
        internal static ImmutableArray<Input<string>> AllAliases(List<Input<Alias>> childAliases, string childName, string childType, Resource? parent)
        {
            var aliases = ImmutableArray.CreateBuilder<Input<string>>();
            foreach (var childAlias in childAliases)
            {
                aliases.Add(CollapseAliasToUrn(childAlias, childName, childType, parent));
            }
            if (parent != null)
            {
                foreach (var parentAlias in parent._aliases)
                {
                    var parentName = parent.GetResourceName();
                    aliases.Add(Pulumi.Urn.InheritedChildAlias(childName, parentName, parentAlias, childType));
                    foreach (var childAlias in childAliases)
                    {
                        var inheritedAlias = CollapseAliasToUrn(childAlias, childName, childType, parent).Apply(childAliasURN =>
                        {
                            var aliasedChildName = Pulumi.Urn.Name(childAliasURN);
                            var aliasedChildType = Pulumi.Urn.Type(childAliasURN);
                            return Pulumi.Urn.InheritedChildAlias(aliasedChildName, parentName, parentAlias, aliasedChildType);
                        });
                        aliases.Add(inheritedAlias);
                    }
                }
            }
            return aliases.ToImmutable();
        }

        internal static Output<string> CollapseAliasToUrn(
            Input<Alias> alias,
            string defaultName,
            string defaultType,
            Resource? defaultParent)
        {
            return alias.ToOutput().Apply(a =>
            {
                if (a.Urn != null)
                {
                    CheckNull(a.Name, nameof(a.Name));
                    CheckNull(a.Type, nameof(a.Type));
                    CheckNull(a.Project, nameof(a.Project));
                    CheckNull(a.Stack, nameof(a.Stack));
                    CheckNull(a.Parent, nameof(a.Parent));
                    CheckNull(a.ParentUrn, nameof(a.ParentUrn));
                    if (a.NoParent)
                        ThrowAliasPropertyConflict(nameof(a.NoParent));

                    return Output.Create(a.Urn);
                }

                var name = a.Name ?? defaultName;
                var type = a.Type ?? defaultType;
                var project = a.Project ?? Deployment.Instance.ProjectName;
                var stack = a.Stack ?? Deployment.Instance.StackName;

                var parentCount =
                    (a.Parent != null ? 1 : 0) +
                    (a.ParentUrn != null ? 1 : 0) +
                    (a.NoParent ? 1 : 0);

                if (parentCount >= 2)
                {
                    throw new ArgumentException(
$"Only specify one of '{nameof(Alias.Parent)}', '{nameof(Alias.ParentUrn)}' or '{nameof(Alias.NoParent)}' in an {nameof(Alias)}");
                }

                var (parent, parentUrn) = GetParentInfo(defaultParent, a);

                if (name == null)
                    throw new ArgumentException($"No valid '{nameof(a.Name)}' passed in for alias.");

                if (type == null)
                    throw new ArgumentException($"No valid '{nameof(a.Type)}' passed in for alias.");

                return Pulumi.Urn.Create(name, type, parent, parentUrn, project, stack);
            });
        }


        private static void CheckNull<T>(T? value, string name) where T : class
        {
            if (value != null)
            {
                ThrowAliasPropertyConflict(name);
            }
        }

        private static void ThrowAliasPropertyConflict(string name)
            => throw new ArgumentException($"{nameof(Alias)} should not specify both {nameof(Alias.Urn)} and {name}");

        private static (Resource? parent, Input<string>? urn) GetParentInfo(Resource? defaultParent, Alias alias)
        {
            if (alias.Parent != null)
                return (alias.Parent, null);

            if (alias.ParentUrn != null)
                return (null, alias.ParentUrn);

            if (alias.NoParent)
                return (null, null);

            return (defaultParent, null);
        }


        private static Task<ImmutableArray<Resource>> GatherExplicitDependenciesAsync(InputList<Resource> resources)
            => resources.ToOutput().GetValueAsync(whenUnknown: ImmutableArray<Resource>.Empty);

        internal static IEnumerable<Resource> GetAllTransitivelyReferencedResources(
            HashSet<Resource> resources)
        {
            // Go through 'resources', but transitively walk through **Component** resources, collecting any
            // of their child resources.  This way, a Component acts as an aggregation really of all the
            // reachable resources it parents.  This walking will stop when it hits custom resources.
            //
            // This function also terminates at remote components, whose children are not known to the Node SDK directly.
            // Remote components will always wait on all of their children, so ensuring we return the remote component
            // itself here and waiting on it will accomplish waiting on all of it's children regardless of whether they
            // are returned explicitly here.
            //
            // In other words, if we had:
            //
            //                  Comp1
            //              /     |     \
            //          Cust1   Comp2  Remote1
            //                  /   \       \
            //              Cust2   Cust3  Comp3
            //              /                 \
            //          Cust4                Cust5
            //
            // Then the transitively reachable resources of Comp1 will be [Cust1, Cust2, Cust3, Remote1]. It
            // will *not* include:
            // * Cust4 because it is a child of a custom resource
            // * Comp2 because it is a non-remote component resoruce
            // * Comp3 and Cust5 because Comp3 is a child of a remote component resource
            var transitivelyReachableResources = GetTransitivelyReferencedChildResourcesOfComponentResources(resources);

            return transitivelyReachableResources.Where(res =>
            {
                switch (res)
                {
                    case CustomResource _: return true;
                    case ComponentResource component: return component.remote;
                    default: return false; // Unreachable
                }
            });
        }

        internal static async Task<HashSet<string>> GetAllTransitivelyReferencedResourceUrnsAsync(
            HashSet<Resource> resources)
        {
            var transitivelyReachableCustomResources = GetAllTransitivelyReferencedResources(resources);
            var tasks = transitivelyReachableCustomResources.Select(r => r.Urn.GetValueAsync(whenUnknown: ""));
            var urns = await Task.WhenAll(tasks).ConfigureAwait(false);
            return new HashSet<string>(urns.Where(urn => !string.IsNullOrEmpty(urn)));
        }

        /// <summary>
        /// Recursively walk the resources passed in, returning them and all resources reachable from
        /// <see cref="Resource.ChildResources"/> through any **Component** resources we encounter.
        /// </summary>
        private static HashSet<Resource> GetTransitivelyReferencedChildResourcesOfComponentResources(HashSet<Resource> resources)
        {
            // Recursively walk the dependent resources through their children, adding them to the result set.
            var result = new HashSet<Resource>();
            AddTransitivelyReferencedChildResourcesOfComponentResources(resources, result);
            return result;
        }

        private static void AddTransitivelyReferencedChildResourcesOfComponentResources(HashSet<Resource> resources, HashSet<Resource> result)
        {
            foreach (var resource in resources)
            {
                if (result.Add(resource))
                {
                    if (resource is ComponentResource)
                    {
                        HashSet<Resource> childResources;
                        lock (resource.ChildResources)
                        {
                            childResources = new HashSet<Resource>(resource.ChildResources);
                        }
                        AddTransitivelyReferencedChildResourcesOfComponentResources(childResources, result);
                    }
                }
            }
        }

        private readonly struct PrepareResult
        {
            public readonly Struct SerializedProps;
            public readonly string ParentUrn;
            public readonly string ProviderRef;
            public readonly Dictionary<string, string> ProviderRefs;
            public readonly HashSet<string> AllDirectDependencyUrns;
            public readonly Dictionary<string, HashSet<string>> PropertyToDirectDependencyUrns;
            public readonly List<Pulumirpc.Alias> Aliases;
            public readonly List<Pulumirpc.Callback> Transforms;
            public readonly List<Pulumirpc.Callback> StateMigrations;
            public readonly Pulumirpc.RegisterResourceRequest.Types.ResourceHooksBinding? Hooks;
            public readonly string? PackageRef;
            /// <summary>
            /// Returns whether the resource monitor we are connected to supports the "aliasSpec" feature across the RPC interface.
            /// When that is not the case, use only use the URNs of the aliases to populate the AliasURNs field of RegisterResourceRequest,
            /// otherwise we pass the full structure of the Aliases field to the resource monitor.
            /// </summary>
            public readonly bool SupportsAliasSpec;

            public PrepareResult(
                Struct serializedProps,
                string parentUrn,
                string providerRef,
                Dictionary<string, string> providerRefs,
                HashSet<string> allDirectDependencyUrns,
                Dictionary<string,
                HashSet<string>> propertyToDirectDependencyUrns,
                List<Pulumirpc.Alias> aliases,
                bool supportsAliasSpec,
                List<Pulumirpc.Callback> transforms,
                List<Pulumirpc.Callback> stateMigrations,
                Pulumirpc.RegisterResourceRequest.Types.ResourceHooksBinding? hooks = null,
                string? packageRef = null)
            {
                SerializedProps = serializedProps;
                ParentUrn = parentUrn;
                ProviderRef = providerRef;
                ProviderRefs = providerRefs;
                AllDirectDependencyUrns = allDirectDependencyUrns;
                PropertyToDirectDependencyUrns = propertyToDirectDependencyUrns;
                SupportsAliasSpec = supportsAliasSpec;
                Aliases = aliases;
                Transforms = transforms;
                StateMigrations = stateMigrations;
                Hooks = hooks;
                PackageRef = packageRef;
            }
        }
    }
}
