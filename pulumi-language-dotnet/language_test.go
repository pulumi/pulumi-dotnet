// Copyright 2016-2024, Pulumi Corporation.
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

package main

import (
	"bufio"
	"fmt"
	"io"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"testing"

	"github.com/pulumi/pulumi/sdk/v3/go/common/util/contract"
	"github.com/pulumi/pulumi/sdk/v3/go/common/util/rpcutil"
	pulumirpc "github.com/pulumi/pulumi/sdk/v3/proto/go"
	testingrpc "github.com/pulumi/pulumi/sdk/v3/proto/go/testing"
	"github.com/stretchr/testify/assert"
	"github.com/stretchr/testify/require"
	"google.golang.org/grpc"
	"google.golang.org/grpc/credentials/insecure"
)

func runTestingHost(t *testing.T) (string, testingrpc.LanguageTestClient) {
	// We can't just go run the pulumi-test-language package because of
	// https://github.com/golang/go/issues/39172, so we build it to a temp file then run that.
	binary := t.TempDir() + "/pulumi-test-language"
	cmd := exec.CommandContext(t.Context(),
		"go", "build", "-o", binary, "github.com/pulumi/pulumi/pkg/v3/testing/pulumi-test-language")
	output, err := cmd.CombinedOutput()
	t.Logf("build output: %s", output)
	require.NoError(t, err)

	cmd = exec.Command(binary)
	stdout, err := cmd.StdoutPipe()
	require.NoError(t, err)
	stderr, err := cmd.StderrPipe()
	require.NoError(t, err)
	stderrReader := bufio.NewReader(stderr)

	var wg sync.WaitGroup
	wg.Add(1)
	go func() {
		for {
			text, err := stderrReader.ReadString('\n')
			if err != nil {
				wg.Done()
				return
			}
			t.Logf("engine: %s", text)
		}
	}()

	err = cmd.Start()
	require.NoError(t, err)

	stdoutBytes, err := io.ReadAll(stdout)
	require.NoError(t, err)

	address := string(stdoutBytes)

	conn, err := grpc.NewClient(
		address,
		grpc.WithTransportCredentials(insecure.NewCredentials()),
		grpc.WithUnaryInterceptor(rpcutil.OpenTracingClientInterceptor()),
		grpc.WithStreamInterceptor(rpcutil.OpenTracingStreamClientInterceptor()),
		rpcutil.GrpcChannelOptions(),
	)
	require.NoError(t, err)

	client := testingrpc.NewLanguageTestClient(conn)

	t.Cleanup(func() {
		assert.NoError(t, cmd.Process.Kill())
		wg.Wait()
		// We expect this to error because we just killed it.
		contract.IgnoreError(cmd.Wait())
	})

	return address, client
}

// Add test names here that are expected to fail and the reason why they are failing
var expectedFailures = map[string]string{
	"l1-builtin-can": "#489 codegen not implemented",
	"l1-builtin-try": "#490 codegen not implemented",
	"l1-proxy-index": "dotnet build failed: codegen emits PascalCase property access on anonymous dicts and dynamic lambdas", //nolint:lll
	"l2-resource-asset-archive": "" +
		"The namespace 'Pulumi.AssetArchive' conflicts with the type 'AssetArchive' in 'Pulumi, Version=1.0.0.0",
	"l2-provider-grpc-config":               "dotnet build failed",
	"l2-provider-grpc-config-secret":        "dotnet build failed",
	"l2-provider-grpc-config-schema-secret": "dotnet build failed",
	"l2-proxy-index":                        "dotnet build failed",
	"l2-resource-secret":                    "test hanging",
	"l2-namespaced-provider":                "error CS0117: 'ResourceArgs' does not contain a definition for 'ResourceRef'",       //nolint:lll
	"l1-config-types-object":                "dotnet build failed: Cannot initialize type 'object' with a collection initializer", //nolint:lll

	// TODO: This is a codegen bug, we're translating {} to null
	"l2-plain": "System.ArgumentNullException: [Input] Pulumi.Plain.Inputs.DataArgs._stringMap is required but was not given a value (Parameter '_stringMap')", //nolint:lll

	"l1-builtin-object": "Fail after updating to 3.224: KeyNotFoundException: The given key 'keyMissing' was not present in the dictionary. ", //nolint:lll
	"l2-builtin-object": "Fail after updating to 3.224: Invalid expression term ')'",

	"l3-for-resource": "Fail after updating to 3.226",

	"l2-resource-optional": "Fail after updating to 3.229: dotnet build failed: Cannot implicitly convert type 'int[]' to 'Pulumi.InputList<double>'", //nolint:lll

	"l2-snake-names":      "Fail after updating to 3.226",
	"l2-keywords":         "SDK build failed: duplicate Lambda definition and member name conflicts with enclosing type",
	"l3-deferred-outputs": "dotnet build failed: operator '!' cannot be applied to Input<bool> and undefined names", //nolint:lll

	"l3-rewrite-conversions": "dotnet build failed: multiple type conversion errors (int[] to InputList<double>, string to Input<bool>)", //nolint:lll
	// l3-range-ref was split by range kind in pulumi/pulumi#23632 (v3.248.0); all three inherit the
	// original "dotnet build failed: List<Target> missing K1/Name members" range-ref codegen bug.
	"l3-range-map-ref":    "Fail after updating to 3.248: dotnet build failed: List<Target> missing K1/Name members",                                                 //nolint:lll
	"l3-range-bool-ref":   "Fail after updating to 3.248: dotnet build failed: List<Target> missing K1/Name members",                                                 //nolint:lll
	"l2-raw-string-bytes": "the .NET SDK does not set accepts_byte_string: strings containing non-UTF8 bytes cannot be received from the engine (added in v3.255.0)", //nolint:lll
	"l3-component-invoke": "dotnet build failed: CS0029 cannot convert Output<string> to Output<dynamic> (added in v3.255.0)",                                        //nolint:lll
	// Not a v3.255.0 regression: the runner ignored preview errors until pulumi/pulumi#24058. The .NET
	// SDK serializes an unknown resource-reference ID as "" and the engine's provider-method Call path
	// builds the provider ref from __self__.id verbatim, yielding the invalid ref 'urn::'.
	"l2-provider-call-explicit": "provider method calls fail in preview: engine rejects provider ref 'urn::' built from empty __self__.id", //nolint:lll

	"l3-component-nested":                "Fail after updating to 3.232: dotnet build failed: operator '!' cannot be applied to Input<bool>", //nolint:lll
	"l3-component-primitive-conversions": "Fail after updating to 3.232",

	"l2-component-call-plain": "Fail after updating to 3.234: plain method call codegen not implemented",

	"l2-primitive-ref-optional": "Fail after updating to 3.246: dotnet build failed: Cannot implicitly convert type 'int[]' to 'Pulumi.InputList<double>'",                                     //nolint:lll
	"l2-resource-any":           "Fail after updating to 3.246: dotnet build failed: CS0826 no best type found for implicitly-typed array",                                                     //nolint:lll
	"l2-resource-schema-secret": "engine omits schema-secret resource outputs from the preview response, so the SDK sees a plain unknown instead of a secret unknown; fix belongs engine-side", //nolint:lll
	"l2-provider-config-enum":   "dotnet SDK generates struct-based [EnumType] for string-backed enums, but programgen emits System.Enum.Parse<T> which only works on real CLR enums",          //nolint:lll

	"l3-range-invoke-output-traversal": "Fail after updating to 3.250: dotnet build failed: CS0021 cannot index Output<ImmutableArray<string>>", //nolint:lll

	"l2-recover-invoke": "Fail after updating to 3.252: CS0029: Cannot implicitly convert type 'string' to 'Pulumi.Input<bool>'", //nolint:lll

	"l2-invoke-per-value-deps":          "the .NET SDK does not support INVOKE_OUTPUT_VALUES: invoke results union the dependencies of all args instead of tracking them per value, so d depends on {a, b} instead of {b} (added in v3.268.0)", //nolint:lll
	"l3-component-provider-inheritance": "the .NET SDK does not inherit the providers map into remote components: an extra default provider is created instead of the explicit one (added in v3.256.0)",                                        //nolint:lll

	"l1-for-expression":      "dotnet build failed: programgen emits invalid C# for `for` expressions: CS1525 invalid expression term '.' (added in v3.257.0)",                                           //nolint:lll
	"l2-nested-collections":  "dotnet build failed: sdkgen emits plain nested dictionaries instead of typed outputs for deeply nested collections: CS1061 no definition for 'Outer' (added in v3.257.0)", //nolint:lll
	"l2-reserved-names":      "sdk packing for reservednames: CS0542 'ElementType' member name cannot be the same as its enclosing type (added in v3.257.0)",                                             //nolint:lll
	"l2-resource-hook-panic": "dotnet build failed: programgen emits invalid hook argument: CS1503 cannot convert from 'object' to 'System.Diagnostics.ProcessStartInfo' (added in v3.257.0)",            //nolint:lll

	"l1-component-sourceless": "programgen does not support components declared without a source (pcl.Component.Program == nil): nil pointer dereference in AnnotateComponentInputs (added in v3.259.0)",                                       //nolint:lll
	"l3-map-keys":             "dotnet build failed: programgen emits a local component output of the wrong map type: CS0029 cannot convert Output<ImmutableDictionary<string, bool>> to Output<Dictionary<string, bool>> (added in v3.259.0)", //nolint:lll

	"l2-kebab-names":                    "sdkgen emits kebab-case token members verbatim in C# type and file names: CS1514 '{' expected in Another-resource.cs (kebab member tokens allowed since v3.260.0, pulumi/pulumi#24440)", //nolint:lll
	"l2-discriminated-union-marked-key": "dotnet build failed: programgen emits CS0029 cannot convert Output<Union<VariantOne, VariantTwo>> to InputUnion<VariantOneArgs, VariantTwoArgs> (added in v3.260.0)",                    //nolint:lll

	"l1-builtin-range": "dotnet build failed: programgen does not implement the range built-in and emits a TODO string: CS1010 newline in constant (added in v3.265.0)", //nolint:lll

	"l2-call-per-value-deps": "the .NET SDK does not support CALL_OUTPUT_VALUES: call results do not track dependencies per value, so g depends on {pa, pb} instead of {pa, c} (added in v3.270.0)", //nolint:lll

	"l2-component-output-value-input-deps": "the .NET SDK sends a nested component input as one OutputValue instead of an object with per-leaf OutputValues: refs missing or not an object (added in v3.274.0)", //nolint:lll

	"l2-failed-create-component-shutdown": "the .NET SDK ignores the pulumi-error-already-reported gRPC trailer and reports \"resource monitor shut down while waiting for construct to complete\" as an extra error (added in v3.279.0, pulumi/pulumi#25812)", //nolint:lll
	"l2-resource-array-or-any-object":     "dotnet build failed: programgen emits a collection initializer for a list typed as a union with any: CS1922 cannot initialize InputUnion<ImmutableArray<ItemArgs>, object> (added in v3.279.0)",                    //nolint:lll
	"l2-resource-array-or-any-primitive":  "dotnet build failed: programgen emits a collection initializer for a list typed as a union with any: CS1922 cannot initialize InputUnion<ImmutableArray<string>, object> (added in v3.279.0)",                      //nolint:lll
	"l2-quoted-names":                     "SDK build failed: codegen emits schema names with '-', '.' and '/' verbatim as C# identifiers: CS1001 Identifier expected (added in v3.280.0)",                                                                     //nolint:lll
	"l2-resource-failure-source-context":  "the .NET SDK does not send a source position or stack trace with RegisterResource, so the failed-create diagnostic has no source context (added in v3.280.0)",                                                      //nolint:lll

	"l1-config-missing": "#1330 the .NET SDK missing-config message says 'Missing Required' and omits --secret and --stack from the hint (added in v3.281.0)",                                 //nolint:lll
	"l3-splat":          "#1331 dotnet build failed: programgen emits .Select on a splat over a single value (CS1061) and `new() { }` for Input<DataArgs> (CS1729) (cases added in v3.281.0)", //nolint:lll

}

// Add program overrides here for programs that can't yet be generated correctly due to programgen bugs.
var programOverrides = map[string]*testingrpc.PrepareLanguageTestsRequest_ProgramOverride{
	// TODO[pulumi/pulumi#18741]: Remove when programgen support for call is implemented.
	"l2-component-property-deps": {
		Paths: []string{
			filepath.Join("testdata", "overrides", "l2-component-property-deps"),
		},
	},
}

func TestLanguage(t *testing.T) {
	t.Parallel()

	engineAddress, engine := runTestingHost(t)
	err := exec.CommandContext(t.Context(), "dotnet", "nuget", "locals", "all", "--clear").Run()
	require.NoError(t, err)

	tests, err := engine.GetLanguageTests(t.Context(), &testingrpc.GetLanguageTestsRequest{})
	require.NoError(t, err)

	cancel := make(chan bool)

	// Run the language plugin
	handle, err := rpcutil.ServeWithOptions(rpcutil.ServeOptions{
		Init: func(srv *grpc.Server) error {
			host := newLanguageHost(engineAddress, "", "")
			pulumirpc.RegisterLanguageRuntimeServer(srv, host)
			return nil
		},
		Cancel: cancel,
	})
	require.NoError(t, err)

	// Create a temp project dir for the test to run in
	rootDir := t.TempDir()

	snapshotDir := "./testdata/"

	// Prepare to run the tests
	prepare, err := engine.PrepareLanguageTests(t.Context(), &testingrpc.PrepareLanguageTestsRequest{
		LanguagePluginName:   "dotnet",
		LanguagePluginTarget: fmt.Sprintf("127.0.0.1:%d", handle.Port),
		TemporaryDirectory:   rootDir,
		SnapshotDirectory:    snapshotDir,
		CoreSdkDirectory:     "../sdk/Pulumi",
		SnapshotEdits: []*testingrpc.PrepareLanguageTestsRequest_Replacement{
			{
				Pattern:     rootDir + "/artifacts",
				Replacement: "ROOT/artifacts",
			},
		},
		ProgramOverrides: programOverrides,
	})
	require.NoError(t, err)

	for _, tt := range tests.Tests {
		tt := tt
		t.Run(tt, func(t *testing.T) {
			t.Parallel()
			if expected, ok := expectedFailures[tt]; ok {
				t.Skipf("test %s is expected to fail: %s", tt, expected)
			}
			if strings.HasPrefix(tt, "policy-") {
				t.Skipf("dotnet doesn't support policy tests yet: %s", tt)
			}
			if strings.HasPrefix(tt, "provider-") {
				t.Skipf("dotnet doesn't support provider tests yet: %s", tt)
			}

			result, err := engine.RunLanguageTest(t.Context(), &testingrpc.RunLanguageTestRequest{
				Token: prepare.Token,
				Test:  tt,
			})

			require.NoError(t, err)
			for _, msg := range result.Messages {
				t.Log(msg)
			}
			t.Logf("stdout: %s", result.Stdout)
			t.Logf("stderr: %s", result.Stderr)
			assert.True(t, result.Success)
		})
	}

	t.Cleanup(func() {
		close(cancel)
		assert.NoError(t, <-handle.Done)
	})
}
