using System.Collections.Concurrent;
using System.Text.Json;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Api;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Mapping;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compatibility;

internal static class ContentMapperTests
{
    internal static async Task Run(Utf8String repository)
    {
        int assertions = 0;
        void Check(bool valid, Utf8String message)
        {
            assertions++;
            if (!valid)
                throw new InvalidDataException(message.ToString());
        }
        static JsonElement Json(Utf8String text)
        {
            using var document = JsonDocument.Parse(text.Memory);
            return document.RootElement.Clone();
        }
        static Utf8String Quoted(Utf8String value)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
                writer.WriteStringValue(value);
            return Utf8String.FromString(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        }
        Utf8String fixture = Utf8String.FromString(Path.GetFullPath(Path.Combine(repository.ToString(), "csharp/tests/fixtures/mappers/mapper.mjs")));
        Utf8String artifacts = Utf8String.FromString(Path.GetFullPath(Path.Combine(repository.ToString(), "built/csharp/mapper-artifacts")));
        Directory.CreateDirectory(artifacts.ToString());
        var options = new CompilerOptions();
        options.Set("runExternalCode"u8, Json("true"u8));
        options.Set("noLib"u8, Json("true"u8));
        options.Set("target"u8, Json("\"esnext\""u8));
        options.Set("strict"u8, Json("true"u8));
        ContentMapper Mapper(Utf8String? json = null, bool dynamic = false, Utf8String? encoding = null, Utf8String? source = null) =>
            new(
                "fixture"u8,
                [".view"u8],
                Json(json ?? Utf8String.Copy("{}"u8)),
                repository,
                "fixture"u8,
                "1"u8,
                ["node"u8, fixture, encoding ?? Utf8String.Copy("utf-8"u8), source ?? Utf8String.Copy("fixture"u8)],
                Json("[\"target\",\"strict\"]"u8),
                dynamic);
        ParsedConfig Config(ContentMapper mapper, Utf8String? name = null, Utf8String[]? files = null) =>
            new(name ?? Utf8String.Copy("/project/tsconfig.json"u8), options, files ?? [], [], [], []) { ContentMappers = [mapper] };
        static JsonElement State(MapperResult result)
        {
            Utf8String text = result.Canonical.Text.Text;
            int start = text.Span.IndexOf((byte)'{'), end = text.Span.IndexOf((byte)';');
            using var document = JsonDocument.Parse(text[start..end].Memory);
            return document.RootElement.Clone();
        }
        var events = new ConcurrentQueue<Utf8String>();
        var waitArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var host = new ContentMapperHost(log: line =>
        {
            events.Enqueue(line);
            if (line.Contains("/project/wait.view"u8, StringComparison.Ordinal))
                waitArrived.TrySetResult();
        }))
        {
            var mapper = Mapper();
            var config = Config(mapper);
            var first = await host.GetProjectAsync(config);
            var second = await host.GetProjectAsync(config);
            Utf8String identity = await first.IdentityAsync(mapper);
            Check(
                host.Timings().Count == 0 && identity.StartsWith("fixture@1:"u8, StringComparison.Ordinal),
                "Static identities do not start a process"u8);
            var left = State(await first.TransformAsync(mapper, "/project/a.view"u8, new SourceText("x"u8)));
            var right = State(await second.TransformAsync(mapper, "/project/b.view"u8, new SourceText("y"u8)));
            Check(left.GetProperty("pid"u8).GetInt32() == right.GetProperty("pid"u8).GetInt32(), "Equivalent leases share a process"u8);
            Check(
                JsonStrings.GetString(left.GetProperty("handle"u8)) == JsonStrings.GetString(right.GetProperty("handle"u8))
                    && right.GetProperty("openCount"u8).GetInt32() == 1,
                "Equivalent leases share one mapper project"u8);
            Check(left.GetProperty("compilerOptions"u8).GetProperty("target"u8).ValueKind == JsonValueKind.Number
                && left.GetProperty("compilerOptions"u8).GetProperty("strict"u8).GetBoolean(),
                "Declared compiler options retain wire enum values"u8);
            Check(left.GetProperty("compilerOptions"u8).GetProperty("noLib"u8).GetBoolean(), "Project opening includes undeclared options"u8);
            using var declaredOptions = JsonDocument.Parse(ContentMapperHost.DeclaredOptions(mapper, options));
            Check(!declaredOptions.RootElement.TryGetProperty("noLib"u8, out _), "Transform identity includes only declared options"u8);
            await first.DisposeAsync();
            Check(
                State(await second.TransformAsync(mapper, "/project/b.view"u8, new SourceText("y"u8))).GetProperty("openCount"u8).GetInt32() == 1,
                "Disposing one lease preserves another"u8);
            using var cancel = new CancellationTokenSource();
            var waiting = second.TransformAsync(mapper, "/project/wait.view"u8, new SourceText("wait"u8), cancel.Token).AsTask();
            await waitArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            try
            {
                await waiting;
                throw new InvalidDataException("Expected cancellation");
            }
            catch (OperationCanceledException)
            {
                assertions++;
            }
            Check(
                (await second.TransformAsync(mapper, "/project/b.view"u8, new SourceText("y"u8))).Canonical.Text.Length > 0,
                "Cancellation preserves connection framing"u8);
            await second.RefreshAsync();
            var refreshed = State(await second.TransformAsync(mapper, "/project/b.view"u8, new SourceText("y"u8)));
            Check(
                refreshed.GetProperty("openCount"u8).GetInt32() == 2 && refreshed.GetProperty("closeCount"u8).GetInt32() == 1,
                "Refresh closes and reopens the project"u8);
            await host.SetLocaleAsync("ja-JP"u8);
            var localized = State(await second.TransformAsync(mapper, "/project/b.view"u8, new SourceText("y"u8)));
            Check(
                localized.GetProperty("pid"u8).GetInt32() != left.GetProperty("pid"u8).GetInt32()
                    && JsonStrings.GetString(localized.GetProperty("locale"u8)) == "ja-JP"u8,
                "Locale changes restart processes and project handles"u8);
            await second.DisposeAsync();
            Check(host.Timings().Where(t => t.Operation == "closeProject"u8).Sum(t => t.Count) == 2, "Last lease closes its project"u8);
        }
        Utf8String dynamicFile = Utf8String.FromString(Path.Combine(artifacts.ToString(), "mapper.config"));
        await File.WriteAllTextAsync(dynamicFile.ToString(), "first");
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper(Utf8String.Copy("{\"dynamicFile\":"u8) + Quoted(dynamicFile) + "}"u8, true);
            await using var project = await host.GetProjectAsync(Config(mapper));
            Utf8String first = await project.IdentityAsync(mapper);
            Check((await project.WatchedFilesAsync()).SequenceEqual([dynamicFile]), "Dynamic watch dependencies are retained"u8);
            await File.WriteAllTextAsync(dynamicFile.ToString(), "second");
            await project.RefreshAsync();
            Check(await project.IdentityAsync(mapper) != first, "Dynamic configuration invalidates transform identity"u8);
        }
        var openArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var host = new ContentMapperHost(log: line =>
        {
            if (line.Contains("openProject"u8, StringComparison.Ordinal))
                openArrived.TrySetResult();
        }))
        {
            var mapper = Mapper("{\"openDelay\":100}"u8);
            await using var project = await host.GetProjectAsync(Config(mapper));
            using var cancellation = new CancellationTokenSource();
            var operation = project.TransformAsync(mapper, "/project/a.view"u8, new SourceText("first"u8), cancellation.Token).AsTask();
            await openArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            try
            {
                await operation;
                throw new InvalidDataException("Expected open cancellation");
            }
            catch (OperationCanceledException)
            {
                assertions++;
            }
            Check(
                State(
                    await project.TransformAsync(
                        mapper,
                        "/project/b.view"u8,
                        new SourceText("second"u8))).GetProperty("openCount"u8).GetInt32() == 1,
                "A canceled caller does not abandon or duplicate shared project initialization"u8);
            await using var other = await host.GetProjectAsync(Config(mapper, "/other/tsconfig.json"u8));
            var first = State(await project.TransformAsync(mapper, "/project/c.view"u8, new SourceText("first"u8)));
            var second = State(await other.TransformAsync(mapper, "/other/c.view"u8, new SourceText("second"u8)));
            Check(
                first.GetProperty("pid"u8).GetInt32() == second.GetProperty("pid"u8).GetInt32()
                    && JsonStrings.GetString(first.GetProperty("handle"u8)) != JsonStrings.GetString(second.GetProperty("handle"u8)),
                "Distinct projects share a process while retaining separate configuration handles"u8);
        }
        foreach (var (encoding, source) in new[] { (Utf8String.Copy("utf-16"u8), Utf8String.Copy("fixture"u8)), (Utf8String.Copy("utf-32"u8), Utf8String.Copy("fixture"u8)), (Utf8String.Copy("utf-8"u8), Utf8String.Copy("ts"u8)), (Utf8String.Copy("utf-8"u8), Utf8String.Copy("TypeScript"u8)), (Utf8String.Copy("utf-8"u8), Utf8String.Copy(" "u8)) })
        {
            await using var host = new ContentMapperHost();
            var mapper = Mapper(encoding: encoding, source: source);
            await using var project = await host.GetProjectAsync(Config(mapper));
            try
            {
                await project.TransformAsync(mapper, "/project/a.view"u8, new SourceText("x"u8));
                throw new InvalidDataException("Expected invalid handshake");
            }
            catch (MapperException e) when (e.Stage == MapperFailure.Initialize)
            {
                assertions++;
            }
        }
        {
            await using var host = new ContentMapperHost();
            var mapper = Mapper(
                "{\"result\":{\"text\":\"😀\",\"extension\":\".ts\",\"mappings\":[[0,4,0,4,0]],\"diagnostics\":[{\"start\":0,\"length\":4,\"code\":44,\"messageText\":\"message\"}]}}"u8);
            await using var project = await host.GetProjectAsync(Config(mapper));
            var mapped = await project.TransformAsync(mapper, "/project/a.view"u8, new SourceText("😀"u8));
            Check(
                mapped.Canonical.Mappings.Segments[0].VirtualEnd == 4 && mapped.Diagnostics[0].Length == 4,
                "Mapper coordinates are UTF-8 byte offsets"u8);
        }
        var invalidResults = new Utf8String[]        {
            "{\"text\":\"😀\",\"extension\":\".ts\",\"mappings\":[[1,1,0,2,1]]}"u8,
            "{\"text\":\"x\",\"extension\":\".bad\"}"u8,
            "{\"text\":\"x\",\"extension\":\".ts\",\"mappings\":[[0,1,0,2,0]]}"u8,
            "{\"text\":\"x\",\"extension\":\".ts\",\"diagnosticDirectives\":{\"directives\":[[0,1,0,1,1]]}}"u8,
            "{\"text\":\"x\",\"extension\":\".ts\",\"diagnosticDirectives\":{\"directives\":[[0,1,0,1,7]]}}"u8,
            "{\"text\":\"xx\",\"extension\":\".ts\",\"diagnosticDirectives\":{\"directives\":[[0,1,0,2,0],[0,1,1,2,0]]}}"u8
        };
        foreach (Utf8String invalid in invalidResults)
        {
            await using var host = new ContentMapperHost();
            var mapper = Mapper(Utf8String.Copy("{\"result\":"u8) + invalid + "}"u8);
            await using var project = await host.GetProjectAsync(Config(mapper));
            try
            {
                await project.TransformAsync(mapper, "/project/a.view"u8, new SourceText("😀"u8));
                throw new InvalidDataException("Expected invalid mapping response");
            }
            catch (Exception e) when (e is MapperException or MappingException)
            {
                assertions++;
            }
        }
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper(
                "{\"result\":{\"text\":\"import './dep'; export const value=1;\",\"extension\":\".ts\",\"supplemental\":[{\"text\":\"export const extra=1;\",\"extension\":\".ts\"}]}}"u8);
            var config = Config(mapper, files: ["/project/main.view"u8]);
            var fs = new MemoryFileSystem(
                new Dictionary<Utf8String, byte[]>
                {
                    ["/project/main.view"u8] = Wtf8.Encode("<view>😀</view>"),
                    ["/project/dep.ts"u8] = Wtf8.Encode("export const dep=1;")
                });
            await using var project = await host.GetProjectAsync(config);
            var program = await CompilerProgram.CreateAsync(fs, "/project"u8, config, mapperProject: project);
            Check(
                program.SourceFiles.Select(f => f.Syntax.FileName).SequenceEqual(
                    [Utf8String.Copy("/project/dep.ts"u8), Utf8String.Copy("/project/main.view.0.ts"u8), Utf8String.Copy("/project/main.view"u8)]),
                "Mapped imports and supplemental files enter the graph deterministically"u8);
            Check(
                program.GetFile("/project/main.view"u8)!.Mapping?.Original.Text == "<view>😀</view>"u8,
                "Mapped source retains original content"u8);
            Check(
                program.SourceFiles.All(
                    f => f.Syntax.DescendantsAndSelf().All(n => Enumerable.Range(0, n.ChildCount).All(i => n.GetChild(i).Parent == n))),
                "Mapped trees retain parent identity"u8);
            var next = await CompilerProgram.CreateAsync(fs, "/project"u8, config, program, mapperProject: project);
            Check(
                ReferenceEquals(program.GetFile("/project/main.view"u8)!.Syntax, next.GetFile("/project/main.view"u8)!.Syntax),
                "Unchanged mapper identity and output retain syntax and binding ownership"u8);
        }
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper("{\"result\":{\"text\":\"x\",\"extension\":\".invalid\"}}"u8);
            var roots = Enumerable.Range(0, 8).Select(i => Utf8String.Concat("/project/"u8, Utf8String.Format(i), ".view"u8)).ToArray();
            var config = Config(mapper, files: roots);
            var fs = new MemoryFileSystem(roots.ToDictionary(path => path, _ => Wtf8.Encode("original")));
            await using var project = await host.GetProjectAsync(config);
            var program = await CompilerProgram.CreateAsync(fs, "/project"u8, config, mapperProject: project);
            Check(
                program.SourceFiles.Count == 8
                    && program.SourceFiles.All(f => f.Syntax.Source.Length == 0 && f.Mapping?.Original.Text == "original"u8),
                "Failed transforms retain all original source owners"u8);
            Check(host.Timings().Where(t => t.Operation == "transform"u8).Sum(t => t.Count) == 5
                && program.Diagnostics.Count(d => d.Code == Messages.The_content_mapper_0_failed_1_times_and_will_not_be_used.Code) == 1,
                "Mapper failure budget disables exactly once after five failures"u8);
        }
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper();
            await using var project = await host.GetProjectAsync(Config(mapper));
            foreach (Utf8String text in new Utf8String[] { "crash"u8, "after-crash"u8 })
            {
                try
                {
                    await project.TransformAsync(mapper, "/project/a.view"u8, new SourceText(text));
                    throw new InvalidDataException("Expected mapper process failure");
                }
                catch (MapperException e) when (e.Stage == MapperFailure.Request)
                {
                    assertions++;
                }
            }
        }
        Utf8String physicalProject = Utf8String.FromString(Path.Combine(artifacts.ToString(), "project-" + Guid.NewGuid().ToString("N")));
        Utf8String packageDirectory = Utf8String.FromString(Path.Combine(physicalProject.ToString(), "node_modules", "fixture"));
        Directory.CreateDirectory(packageDirectory.ToString());
        await File.WriteAllTextAsync(
            Path.Combine(packageDirectory.ToString(), "package.json"),
            (Utf8String.Copy("{\"name\":\"fixture\",\"version\":\"1\",\"typescript\":{\"contentMapper\":{\"exec\":[\"node\","u8) + Quoted(fixture) + ",\"utf-8\"]}}}"u8).ToString());
        await File.WriteAllTextAsync(
            Path.Combine(physicalProject.ToString(), "tsconfig.json"),
            "{\"compilerOptions\":{\"noLib\":true,\"noEmit\":true},\"include\":[\"*.view\"],\"contentMappers\":[{\"package\":\"fixture\",\"extensions\":[\".view\"]}]}");
        await File.WriteAllTextAsync(Path.Combine(physicalProject.ToString(), "main.view"), "original");
        var physical = new PhysicalFileSystem();
        var parsedConfig = new ConfigParser(physical, physicalProject).Parse(CompilerPath.Combine(physicalProject, "tsconfig.json"u8), options);
        Check(
            parsedConfig.ContentMappers.Length == 1 && parsedConfig.FileNames.Length == 1 && parsedConfig.Diagnostics.Length == 0,
            "Configuration resolves mapper manifests and discovers registered foreign extensions"u8);
        var physicalProgram = await CompilerProgram.CreateAsync(physical, physicalProject, parsedConfig);
        Check(
            physicalProgram.SourceFiles.Single().Mapping is not null,
            "Owned mapper host executes a configuration-discovered package and closes it after construction"u8);
        Utf8String prefix = "<!-- 世界 😀 -->\n"u8, virtualText = "export const value: number = \"bad\";\n"u8;
        Utf8String configFile = CompilerPath.Combine(physicalProject, "tsconfig.json"u8);
        await File.WriteAllTextAsync(Path.Combine(physicalProject.ToString(), "main.view"), (prefix + virtualText).ToString());
        await File.WriteAllTextAsync(configFile.ToString(), (Utf8String.Copy("{\"compilerOptions\":{\"noLib\":true},\"files\":[\"main.view\"],\"contentMappers\":[{\"package\":\"fixture\",\"extensions\":[\".view\"],\"options\":{\"result\":{\"text\":"u8)
            + Quoted(virtualText) + ",\"extension\":\".ts\",\"mappings\":[[0,"u8 + Utf8String.Format(virtualText.Length)
            + ","u8 + Utf8String.Format(prefix.Length) + ","u8 + Utf8String.Format(virtualText.Length) + ",0]]}}}]}"u8).ToString());
        await using (var api = new ApiSession(physical, new() { CurrentDirectory = physicalProject, RunExternalCode = true }))
        {
            var handler = (IRpcHandler)api;
            var snapshot = Json(new((await handler.HandleRequestAsync("createSnapshot"u8,
                (Utf8String.Copy("{\"openProjects\":["u8) + Quoted(configFile) + "]}"u8).Memory, default)).Data));
            Utf8String parameters = Utf8String.Copy("{\"snapshot\":"u8) + Utf8String.Format(snapshot.GetProperty("snapshot").GetUInt64())
                + ",\"project\":"u8 + Utf8String.Format(snapshot.GetProperty("projects")[0].GetProperty("handle"u8).GetUInt64()) + "}"u8;
            var diagnostics = Json(new((await handler.HandleRequestAsync("getSemanticDiagnostics"u8, parameters.Memory, default)).Data));
            Check(diagnostics.GetArrayLength() == 1 && diagnostics[0].GetProperty("code").GetInt32() == 2322,
                "Mapped API returns the semantic type error"u8);
            var diagnostic = diagnostics[0];
            int prefixUtf16 = prefix.ToString().Length;
            Check(diagnostic.GetProperty("pos").GetInt32() == prefixUtf16 + 13 && diagnostic.GetProperty("end").GetInt32() == prefixUtf16 + 18,
                "Mapped API diagnostic spans refer to original UTF-16 source"u8);
            Check(diagnostic.GetProperty("startPosition").GetProperty("line").GetInt32() == 1
                && diagnostic.GetProperty("startPosition").GetProperty("character").GetInt32() == 13,
                "Mapped API diagnostic line and column refer to original source"u8);
            Check(diagnostic.GetProperty("sourceLines")[0].GetProperty("text").ValueEquals(virtualText.Span),
                "Mapped API diagnostic formatting context preserves source text"u8);
        }
        var syntax = Parser.ParseSourceFile(new("/project/test.view"u8, ScriptKind.TS), new SourceText("__field + generated"u8));
        var map = new MappedSourceFile(syntax, new SourceText("field"u8), new SpanMap([new(0, 7, 0, 5, MappingKind.Alias)]),
            "/project/test.view.ts"u8,
            "fixture@1"u8,
            "identity"u8,
            [new(0, 5, 0, 7, true, "fixture"u8, (DiagnosticCode)777, "Unused expectation"u8)]);
        var error = new Diagnostic(Messages.Cannot_find_name_0, 0, 7, ["__field"u8]) { FileName = syntax.FileName };
        var presentation = map.Present(error);
        Check(presentation.Length == 5 && presentation.Message.Contains("field"u8, StringComparison.Ordinal)
            && !presentation.Message.Contains("__field"u8, StringComparison.Ordinal) && error.Arguments[0] == "__field"u8,
            "Alias presentation preserves stored diagnostic arguments"u8);
        Check(map.Present(error with { Start = 10, Length = 3 }).Synthesized, "Diagnostics in synthesized gaps retain virtual text"u8);
        Check(map.ApplyDiagnosticDirectives([error]).Count == 0, "Mapped expect directives consume compiler diagnostics"u8);
        var globalRemaining = map.ApplyDiagnosticDirectives([error with { FileName = null }]);
        Check(globalRemaining.Count == 2 && globalRemaining.Any(d => d.FileName is null && d.Code == error.Code)
            && globalRemaining.Any(d => (int)d.Code == 777), "Global diagnostics are not suppressed by mapped directives"u8);
        var external = error with { Source = "fixture"u8, Length = 5 };
        var remaining = map.ApplyDiagnosticDirectives([external]);
        Check(
            remaining.Count == 2 && (int)remaining[1].Code == 777 && remaining[1].Source == "fixture"u8,
            "Mapper errors do not satisfy an expected compiler diagnostic"u8);
        Check(ReferenceEquals(map.Present(external).Text, map.Original), "Mapper-authored ranges are already in original coordinates"u8);

        static MemoryFileSystem VirtualFs(params (string Path, string Text)[] files) =>
            new(files.ToDictionary(file => Utf8String.FromString(file.Path), file => Utf8String.FromString(file.Text).Span.ToArray()),
                caseSensitive: true, currentDirectory: "/"u8);
        static CompilerOptions MapperOptions(bool rewrite = true, bool runExternalCode = true)
        {
            var value = new CompilerOptions();
            value.SetRaw("noLib"u8, "true"u8);
            if (runExternalCode) value.SetRaw("runExternalCode"u8, "true"u8);
            if (rewrite) value.SetRaw("rewriteRelativeImportExtensions"u8, "true"u8);
            return value;
        }
        {
            var fs = VirtualFs(
                ("/project/tsconfig.json", "{\"contentMappers\":[{\"package\":\"mapper\"}]}"),
                ("/project/index.ts", ""),
                ("/project/a.toml", ""),
                ("/project/node_modules/mapper/package.json",
                    "{\"name\":\"mapper\",\"version\":\"1.2.3\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"],\"extensions\":[\".toml\"],\"outputExtensions\":{\".toml\":\".js\"}}}}"));
            var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
            Check(parsed.Diagnostics.Length == 0 && parsed.ContentMappers.Length == 1
                && parsed.ContentMappers[0].Extensions.SequenceEqual([Utf8String.Copy(".toml"u8)])
                && parsed.ContentMappers[0].OutputExtensionFor(".toml"u8, false) == ".js"u8
                && parsed.FileNames.Contains("/project/a.toml"u8),
                "Manifest default extensions and outputExtensions are inherited"u8);
            var withoutFlag = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions(runExternalCode: false));
            Check(withoutFlag.Diagnostics.Length == 0 && withoutFlag.ContentMappers.Length == 1,
                "Content mappers register without runExternalCode"u8);
        }
        {
            var fs = VirtualFs(
                ("/project/tsconfig.json", "{\"include\":[\"src\",\"other\"],\"contentMappers\":[{\"package\":\"mapper\",\"include\":[\"src\"]}]}"),
                ("/project/index.ts", ""),
                ("/project/src/a.toml", ""),
                ("/project/other/b.toml", ""),
                ("/project/node_modules/mapper/package.json",
                    "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"],\"extensions\":[\".toml\"]}}}"));
            var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
            Check(parsed.Diagnostics.Length == 0 && parsed.FileNames.Contains("/project/src/a.toml"u8)
                && !parsed.FileNames.Contains("/project/other/b.toml"u8)
                && parsed.MapperMatcher!.IsUnclaimed("/project/other/b.toml"u8)
                && parsed.MapperMatcher.GetMapperForFileName("/project/src/a.toml"u8) == parsed.ContentMappers[0],
                "Content mapper include filters discovered files and leaves others unclaimed"u8);
        }
        {
            var fs = VirtualFs(
                ("/project/tsconfig.json", "{\"include\":[\"**/*\"],\"contentMappers\":[" +
                    "{\"package\":\"fallback\",\"extensions\":[\".toml\"]}," +
                    "{\"package\":\"mapper\",\"include\":[\"src\"]}," +
                    "{\"package\":\"compound\",\"extensions\":[\".part.toml\"],\"include\":[\"special\"]}]}"),
                ("/project/index.ts", ""),
                ("/project/node_modules/fallback/package.json",
                    "{\"name\":\"fallback\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"]}}}"),
                ("/project/node_modules/mapper/package.json",
                    "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"],\"extensions\":[\".toml\"]}}}"),
                ("/project/node_modules/compound/package.json",
                    "{\"name\":\"compound\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"]}}}"));
            var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
            var matcher = parsed.MapperMatcher!;
            Check(parsed.Diagnostics.Length == 0
                && matcher.GetMapperForFileName("/project/src/a.toml"u8)!.Name == "mapper"u8
                && matcher.GetMapperForFileName("/project/other/b.toml"u8)!.Name == "fallback"u8
                && matcher.GetMapperForFileName("/project/special/widget.part.toml"u8)!.Name == "compound"u8
                && matcher.GetMapperForFileName("/project/other/widget.part.toml"u8)!.Name == "fallback"u8,
                "Content mapper selection prefers include matches then longest extension"u8);
        }
        {
            var fs = VirtualFs(
                ("/project/tsconfig.json", "{\"contentMappers\":[{\"package\":\"mapper\",\"extensions\":[\".vue\"],\"include\":\"src\"}]}"),
                ("/project/index.ts", ""),
                ("/project/node_modules/mapper/package.json",
                    "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"]}}}"));
            var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
            Check(parsed.Diagnostics.Any(d => d.Code == DiagnosticCode.CompilerOption0RequiresAValueOfType1)
                && parsed.ContentMappers.Length == 0, "Invalid content mapper include type is diagnosed"u8);
        }
        {
            foreach (string manifestExtensions in new[] { "null", "\"toml\"", "[1]", "[\"toml\"]", "[\".ts\"]", "[\".foo.ts\"]", "[\".a/b\"]" })
            {
                var fs = VirtualFs(
                    ("/project/tsconfig.json", "{\"contentMappers\":[{\"package\":\"mapper\"}]}"),
                    ("/project/index.ts", ""),
                    ("/project/node_modules/mapper/package.json",
                        "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"],\"extensions\":" + manifestExtensions + "}}}"));
                var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
                Check(parsed.Diagnostics.Length == 1 && parsed.ContentMappers.Sum(mapper => mapper.Extensions.Length) == 0,
                    Utf8String.FromString("Manifest extension validation rejects " + manifestExtensions));
            }
        }
        {
            var fs = VirtualFs(
                ("/project/tsconfig.json", "{\"contentMappers\":[{\"package\":\"mapper\",\"include\":[\"src\"],\"outputExtensions\":{\".vue\":\".js\"}}," +
                    "{\"package\":\"mapper\",\"outputExtensions\":{\".vue\":\".mjs\"}}]}"),
                ("/project/index.ts", ""),
                ("/project/node_modules/mapper/package.json",
                    "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"],\"extensions\":[\".vue\"]}}}"));
            var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
            Check(parsed.Diagnostics.Length == 1
                && parsed.Diagnostics[0].Code == DiagnosticCode.ContentMapper0IsAlsoRegisteredForTheExtension1ButHasAConflictingOutputExtensionsMappingEachRegistrationForThisExtensionMustProduceTheSameOutputFileName
                && parsed.Diagnostics[0].Arguments.SequenceEqual([Utf8String.Copy("mapper"u8), Utf8String.Copy(".vue"u8)])
                && parsed.Diagnostics[0].RelatedInformation.Count == 1,
                "Conflicting outputExtensions mappings are diagnosed"u8);
            var noRewrite = VirtualFs(
                ("/project/tsconfig.json", "{\"contentMappers\":[{\"package\":\"mapper\",\"extensions\":[\".vue\"],\"outputExtensions\":{\".vue\":\".js\"}}]}"),
                ("/project/index.ts", ""),
                ("/project/node_modules/mapper/package.json",
                    "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"]}}}"));
            var rejected = new ConfigParser(noRewrite, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions(rewrite: false));
            Check(rejected.Diagnostics.Any(d => d.Code == DiagnosticCode.ContentMapperOutputExtensionMappingFrom0To1RequiresRewriteRelativeImportExtensionsToBeEnabled),
                "Output extension rewrite requires rewriteRelativeImportExtensions"u8);
        }
        {
            var fs = VirtualFs(
                ("/project/tsconfig.json", "{\"contentMappers\":[{\"package\":\"./mapper\"}]}"),
                ("/project/index.ts", ""),
                ("/project/mapper/package.json",
                    "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"],\"extensions\":[\".vue\"]}}}"));
            var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
            Check(parsed.Diagnostics.Length == 0 && parsed.ContentMappers.Length == 1
                && parsed.ContentMappers[0].PackageDirectory == "/project/mapper"u8,
                "Relative content mapper packages resolve from the declaring config"u8);
            var allowed = new ConfigParser(fs, "/project"u8, directory => directory == "/project/mapper"u8)
                .Parse("/project/tsconfig.json"u8, MapperOptions());
            var denied = new ConfigParser(fs, "/project"u8, _ => false)
                .Parse("/project/tsconfig.json"u8, MapperOptions());
            Check(allowed.Diagnostics.Length == 0 && allowed.ContentMappers.Length == 1
                && denied.ContentMappers.Length == 0
                && denied.Diagnostics.Any(d => d.Code == DiagnosticCode.TheContentMapperPackage0IsOutsideTheOpenWorkspaceAndWillNotBeLoaded),
                "Content mapper package authorization is enforced"u8);
        }
        {
            var fs = VirtualFs(
                ("/project/tsconfig.json", "{\"extends\":\"../shared/base.json\",\"include\":[\"../shared/src\",\"local\",\"other\"]}"),
                ("/shared/base.json", "{\"contentMappers\":[{\"package\":\"mapper\",\"include\":[\"src\",\"${configDir}/local\"]}]}"),
                ("/shared/node_modules/mapper/package.json",
                    "{\"name\":\"mapper\",\"typescript\":{\"contentMapper\":{\"exec\":[\"run\"],\"extensions\":[\".toml\"]}}}"),
                ("/shared/src/a.toml", ""),
                ("/project/local/b.toml", ""),
                ("/project/other/c.toml", ""));
            var parsed = new ConfigParser(fs, "/project"u8).Parse("/project/tsconfig.json"u8, MapperOptions());
            Check(parsed.Diagnostics.Length == 0 && parsed.ContentMappers.Length == 1
                && parsed.FileNames.SequenceEqual([Utf8String.Copy("/shared/src/a.toml"u8), Utf8String.Copy("/project/local/b.toml"u8)]),
                "Inherited mapper include specs are rebased and configDir refers to the extending config"u8);
        }
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper("{\"echo\":true}"u8) with
            {
                Extensions = [Utf8String.Copy(".toml"u8)],
                Include = [Utf8String.Copy("claimed.toml"u8)],
                OutputExtensions = new Dictionary<Utf8String, Utf8String> { [".toml"u8] = ".js"u8 },
                HasOwnOutputExtensions = true
            };
            var rewriteOptions = new CompilerOptions();
            rewriteOptions.SetRaw("noLib"u8, "true"u8);
            rewriteOptions.SetRaw("declaration"u8, "true"u8);
            rewriteOptions.SetRaw("rewriteRelativeImportExtensions"u8, "true"u8);
            rewriteOptions.SetRaw("module"u8, "\"esnext\""u8);
            rewriteOptions.SetRaw("moduleResolution"u8, "\"bundler\""u8);
            rewriteOptions.SetRaw("outDir"u8, "\"/dist\""u8);
            rewriteOptions.SetRaw("allowArbitraryExtensions"u8, "true"u8);
            rewriteOptions.SetRaw("runExternalCode"u8, "true"u8);
            var config = new ParsedConfig("/project/tsconfig.json"u8, rewriteOptions, ["/project/main.ts"u8], [], [], [])
            {
                ContentMappers = [mapper],
                BaseDirectory = "/project"u8,
                MapperMatcher = new ContentMapperMatcher([mapper], "/project"u8, true)
            };
            var fs = new MemoryFileSystem(new Dictionary<Utf8String, byte[]>
            {
                ["/project/main.ts"u8] = Wtf8.Encode("""
                    export { value } from "./claimed.toml";
                    export { other } from "./unclaimed.toml";
                    export const load = (path: string) => import(path);
                    export const loadClaimed = () => import("./claimed.toml");
                    """),
                ["/project/claimed.toml"u8] = Wtf8.Encode("export const value = 1;"),
                ["/project/unclaimed.toml"u8] = Wtf8.Encode("export const other = 2;"),
                ["/project/unclaimed.d.toml.ts"u8] = Wtf8.Encode("export declare const other: 2;")
            });
            await using var project = await host.GetProjectAsync(config);
            var program = await CompilerProgram.CreateAsync(fs, "/project"u8, config, mapperProject: project);
            await program.EmitAsync();
            Utf8String javaScript = new(fs.ReadFile("/dist/main.js"u8)!);
            Check(javaScript.Contains("\"./claimed.js\""u8) && javaScript.Contains("\"./unclaimed.toml\""u8)
                && javaScript.Contains("__rewriteRelativeImportExtension(path"u8),
                "Mapped import specifiers rewrite claimed files and preserve unclaimed ones"u8);
            Utf8String declaration = new(fs.ReadFile("/dist/main.d.ts"u8)!);
            Check(declaration.Contains("\"./claimed.js\""u8) && declaration.Contains("\"./unclaimed.toml\""u8)
                && fs.FileExists("/dist/claimed.d.ts"u8),
                "Declaration emit rewrites mapped import specifiers and declaration outputs"u8);
        }
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper("{\"echo\":true}"u8) with
            {
                Extensions = [Utf8String.Copy(".toml"u8)],
                Include = [Utf8String.Copy("claimed.toml"u8)],
                OutputExtensions = new Dictionary<Utf8String, Utf8String> { [".toml"u8] = ".js"u8 },
                HasOwnOutputExtensions = true
            };
            var rewriteOptions = new CompilerOptions();
            rewriteOptions.SetRaw("noLib"u8, "true"u8);
            rewriteOptions.SetRaw("rewriteRelativeImportExtensions"u8, "true"u8);
            rewriteOptions.SetRaw("module"u8, "\"esnext\""u8);
            rewriteOptions.SetRaw("moduleResolution"u8, "\"bundler\""u8);
            rewriteOptions.SetRaw("runExternalCode"u8, "true"u8);
            var config = new ParsedConfig("/project/tsconfig.json"u8, rewriteOptions, ["/project/main.ts"u8], [], [], [])
            {
                ContentMappers = [mapper],
                BaseDirectory = "/project"u8,
                MapperMatcher = new ContentMapperMatcher([mapper], "/project"u8, true)
            };
            var fs = new MemoryFileSystem(new Dictionary<Utf8String, byte[]>
            {
                ["/project/main.ts"u8] = Wtf8.Encode("export const load = (path: string) => import(path);")
            });
            await using var project = await host.GetProjectAsync(config);
            var program = await CompilerProgram.CreateAsync(fs, "/project"u8, config, mapperProject: project);
            var checker = await program.CreateCheckerAsync();
            var main = program.GetFile("/project/main.ts"u8)!.Syntax;
            await checker.CheckSourceFileAsync(main);
            var diagnostics = checker.DetailedDiagnosticsForProgramFile(main);
            Check(diagnostics.Any(diagnostic => diagnostic.Code == DiagnosticCode.NonLiteralImportPathsCannotBeRewrittenWhenAContentMapperUsesBothIncludeAndAnOutputExtensionsMappingSetDisableDynamicImportExtensionRewritingToDisableRewritingOfNonLiteralImportPaths),
                "Non-literal imports cannot be rewritten when a filtered mapper maps output extensions"u8);
            var disabledOptions = new CompilerOptions();
            disabledOptions.Merge(rewriteOptions);
            disabledOptions.SetRaw("disableDynamicImportExtensionRewriting"u8, "true"u8);
            var disabledConfig = config with { Options = disabledOptions };
            await using var disabledProject = await host.GetProjectAsync(disabledConfig);
            var disabledProgram = await CompilerProgram.CreateAsync(fs, "/project"u8, disabledConfig, mapperProject: disabledProject);
            var disabledChecker = await disabledProgram.CreateCheckerAsync();
            var disabledMain = disabledProgram.GetFile("/project/main.ts"u8)!.Syntax;
            await disabledChecker.CheckSourceFileAsync(disabledMain);
            Check(!disabledChecker.DetailedDiagnosticsForProgramFile(disabledMain).Any(diagnostic =>
                    diagnostic.Code == DiagnosticCode.NonLiteralImportPathsCannotBeRewrittenWhenAContentMapperUsesBothIncludeAndAnOutputExtensionsMappingSetDisableDynamicImportExtensionRewritingToDisableRewritingOfNonLiteralImportPaths),
                "disableDynamicImportExtensionRewriting suppresses the non-literal rewrite diagnostic"u8);
        }
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper("{\"echo\":true}"u8) with
            {
                Extensions = [Utf8String.Copy(".vue"u8)],
                OutputExtensions = new Dictionary<Utf8String, Utf8String> { [".vue"u8] = ".cjs"u8 },
                HasOwnOutputExtensions = true
            };
            var formatOptions = new CompilerOptions();
            formatOptions.SetRaw("noLib"u8, "true"u8);
            formatOptions.SetRaw("declaration"u8, "true"u8);
            formatOptions.SetRaw("module"u8, "\"nodenext\""u8);
            formatOptions.SetRaw("moduleResolution"u8, "\"nodenext\""u8);
            formatOptions.SetRaw("outDir"u8, "\"/dist\""u8);
            formatOptions.SetRaw("rewriteRelativeImportExtensions"u8, "true"u8);
            formatOptions.SetRaw("runExternalCode"u8, "true"u8);
            var config = new ParsedConfig("/src/tsconfig.json"u8, formatOptions, ["/src/Component.vue"u8], [], [], [])
            {
                ContentMappers = [mapper],
                BaseDirectory = "/src"u8,
                MapperMatcher = new ContentMapperMatcher([mapper], "/src"u8, true)
            };
            var fs = new MemoryFileSystem(new Dictionary<Utf8String, byte[]>
            {
                ["/src/package.json"u8] = Wtf8.Encode("{\"type\":\"module\"}"),
                ["/dist/package.json"u8] = Wtf8.Encode("{\"type\":\"commonjs\"}"),
                ["/src/Component.vue"u8] = Wtf8.Encode("export const value = 1;")
            });
            await using var project = await host.GetProjectAsync(config);
            var program = await CompilerProgram.CreateAsync(fs, "/src"u8, config, mapperProject: project);
            var source = program.GetFile("/src/Component.vue"u8)!.Syntax;
            var syntactic = program.SyntacticDiagnostics(source, default);
            Check(syntactic.Any(diagnostic => diagnostic.Code == DiagnosticCode.TheContentMapper0ReturnedVirtualExtension1WhoseModuleFormatDoesNotMatchDeclarationOutput2
                    && diagnostic.Arguments.Length == 3 && diagnostic.Arguments[1] == ".ts"u8 && diagnostic.Arguments[2] == "Component.d.cts"u8),
                "Virtual extension module format must match declaration output format"u8);
            var matchingMapper = mapper with
            {
                OutputExtensions = new Dictionary<Utf8String, Utf8String> { [".vue"u8] = ".mjs"u8 }
            };
            var matchingConfig = config with
            {
                ContentMappers = [matchingMapper],
                MapperMatcher = new ContentMapperMatcher([matchingMapper], "/src"u8, true)
            };
            await using var matchingProject = await host.GetProjectAsync(matchingConfig);
            var matchingProgram = await CompilerProgram.CreateAsync(fs, "/src"u8, matchingConfig, mapperProject: matchingProject);
            Check(!matchingProgram.SyntacticDiagnostics(matchingProgram.GetFile("/src/Component.vue"u8)!.Syntax, default)
                    .Any(diagnostic => diagnostic.Code == DiagnosticCode.TheContentMapper0ReturnedVirtualExtension1WhoseModuleFormatDoesNotMatchDeclarationOutput2),
                "Matching virtual and declaration module formats produce no diagnostic"u8);
        }
        await using (var host = new ContentMapperHost())
        {
            var mapper = Mapper("{\"echo\":true}"u8) with
            {
                Extensions = [Utf8String.Copy(".toml"u8)],
                Include = [Utf8String.Copy("claimed.toml"u8)]
            };
            var unclaimedOptions = new CompilerOptions();
            unclaimedOptions.SetRaw("noLib"u8, "true"u8);
            unclaimedOptions.SetRaw("module"u8, "\"preserve\""u8);
            unclaimedOptions.SetRaw("moduleResolution"u8, "\"bundler\""u8);
            unclaimedOptions.SetRaw("allowArbitraryExtensions"u8, "true"u8);
            unclaimedOptions.SetRaw("rewriteRelativeImportExtensions"u8, "true"u8);
            unclaimedOptions.SetRaw("runExternalCode"u8, "true"u8);
            var config = new ParsedConfig("/project/tsconfig.json"u8, unclaimedOptions, ["/project/main.ts"u8], [], [], [])
            {
                ContentMappers = [mapper],
                BaseDirectory = "/project"u8,
                MapperMatcher = new ContentMapperMatcher([mapper], "/project"u8, true)
            };
            var fs = new MemoryFileSystem(new Dictionary<Utf8String, byte[]>
            {
                ["/project/main.ts"u8] = Wtf8.Encode("import \"./other.toml\";"),
                ["/project/other.toml"u8] = Wtf8.Encode("<template />")
            });
            await using var project = await host.GetProjectAsync(config);
            var program = await CompilerProgram.CreateAsync(fs, "/project"u8, config, mapperProject: project);
            var checker = await program.CreateCheckerAsync();
            var main = program.GetFile("/project/main.ts"u8)!.Syntax;
            await checker.CheckSourceFileAsync(main);
            Check(checker.DetailedDiagnosticsForProgramFile(main).Any(diagnostic =>
                    diagnostic.Code == DiagnosticCode.File0HasARegisteredContentMapperExtensionButDoesNotMatchAnyContentMapperSInclude
                    && diagnostic.Arguments.Length == 1 && diagnostic.Arguments[0] == "/project/other.toml"u8),
                "Unclaimed import targets report the content mapper include diagnostic"u8);
            var fallbackFs = new MemoryFileSystem(new Dictionary<Utf8String, byte[]>
            {
                ["/project/main.ts"u8] = Wtf8.Encode("import \"./other.toml\";"),
                ["/project/other.toml"u8] = Wtf8.Encode("<template />"),
                ["/project/other.d.toml.ts"u8] = Wtf8.Encode("export {};")
            });
            var fallbackProgram = await CompilerProgram.CreateAsync(fallbackFs, "/project"u8, config, mapperProject: project);
            var resolved = fallbackProgram.GetFile("/project/main.ts"u8)!.Resolutions.Single().Resolution;
            Check(resolved.IsResolved && resolved.FileName == "/project/other.d.toml.ts"u8,
                "Unclaimed mapper extensions fall back to declaration files"u8);
        }
        Console.WriteLine($"Content mapper lifecycle and graph: {assertions} assertions");
    }
}
