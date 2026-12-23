namespace TypeScript.Compiler;

/// <summary>
/// Reusable traversal stack for checker services. A checker owns a single
/// instance and is leased to one thread at a time, so the inner buffer can be
/// reused across calls while a nested traversal still gets a private fallback
/// stack instead of corrupting the outer one.
/// </summary>
internal sealed class ReusableStack<T>
{
    private Stack<T>? buffer;
    private bool inUse;

    internal Scope Rent(out Stack<T> stack)
    {
        if (!inUse)
        {
            inUse = true;
            stack = buffer ??= new Stack<T>();
            return new Scope(this);
        }
        stack = new Stack<T>();
        return default;
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly ReusableStack<T>? owner;

        internal Scope(ReusableStack<T> owner) => this.owner = owner;

        public void Dispose()
        {
            if (owner is { } scratch)
            {
                scratch.buffer!.Clear();
                scratch.inUse = false;
            }
        }
    }
}
