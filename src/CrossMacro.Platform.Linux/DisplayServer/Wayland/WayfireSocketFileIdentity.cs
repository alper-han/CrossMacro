namespace CrossMacro.Platform.Linux.DisplayServer.Wayland;

/// <summary>
/// Ownership facts about a Wayfire IPC socket directory entry, read without following symbolic links.
/// </summary>
internal readonly record struct WayfireSocketFileIdentity(uint OwnerUid, bool IsSymbolicLink);
