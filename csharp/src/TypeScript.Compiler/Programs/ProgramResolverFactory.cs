using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Resolution;

namespace TypeScript.Compiler.Programs;

internal sealed record ModuleResolverFactoryContext(
    IFileSystem FileSystem,
    CompilerOptions Options,
    Utf8String CurrentDirectory,
    Utf8String ConfigFile,
    Utf8String TypingsLocation,
    IReadOnlyList<Utf8String> ExtraExtensions,
    PackageJsonCache Packages,
    Utf8String RedirectConfig,
    bool? TraceOverride);

internal sealed record ProgramResolverFactory(Func<ModuleResolverFactoryContext, (ModuleResolver Resolver, Action? Release)> Create);
