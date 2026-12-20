namespace TypeScript.Compiler.Hosts;

/// <summary>Overrides path case sensitivity without changing the underlying filesystem.</summary>
internal sealed class CaseSensitivityFileSystem(IFileSystem inner, bool caseSensitive) : IFileSystem
{
    public bool CaseSensitive { get; } = caseSensitive;
    public bool FileExists(Utf8String path) => inner.FileExists(path);
    public bool DirectoryExists(Utf8String path) => inner.DirectoryExists(path);
    public byte[]? ReadFile(Utf8String path) => inner.ReadFile(path);
    public void WriteFile(Utf8String path, ReadOnlySpan<byte> contents) => inner.WriteFile(path, contents);
    public void AppendFile(Utf8String path, ReadOnlySpan<byte> contents) => inner.AppendFile(path, contents);
    public void Remove(Utf8String path) => inner.Remove(path);
    public void SetTimes(Utf8String path, DateTime accessTimeUtc, DateTime writeTimeUtc) => inner.SetTimes(path, accessTimeUtc, writeTimeUtc);
    public DirectoryEntries GetAccessibleEntries(Utf8String path) => inner.GetAccessibleEntries(path);
    public FileEntry? Stat(Utf8String path) => inner.Stat(path);
    public Utf8String RealPath(Utf8String path) => inner.RealPath(path);
}
