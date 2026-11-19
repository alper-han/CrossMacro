namespace CrossMacro.Daemon.Security;

/// <summary>Clears the process ambient capability set (seam over <c>prctl</c> for tests).</summary>
internal interface IAmbientCapabilities
{
    /// <returns><see langword="true"/> when the ambient set is empty afterwards; otherwise <paramref name="errno"/> holds the error.</returns>
    public bool TryClearAll(out int errno);
}
