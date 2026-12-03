using ManagedWebEngine.Sandbox.Linux;

// ManagedWebEngine.Sandbox.Linux.Launcher --probe
// ManagedWebEngine.Sandbox.Linux.Launcher [--writable folder]... [--read-only folder]... [--memory-limit bytes] -- program [args]...
// Started by the host (IpcEngineConnection), not by people; see LauncherProgram.
return LauncherProgram.Run(args);
