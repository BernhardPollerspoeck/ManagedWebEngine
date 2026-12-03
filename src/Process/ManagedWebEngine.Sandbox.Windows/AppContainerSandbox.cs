using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace ManagedWebEngine.Sandbox.Windows;

/// <summary>
/// The Windows sandbox of the renderer, after Chromium's (sandbox/win): the process runs in an AppContainer without any
/// capability, so at low integrity, with no network (not even loopback), no access to the user's files and no named object
/// outside its own; it sits in a job object that allows no child process, restricts the UI (no foreign window handles,
/// clipboard, desktops, global atoms, system settings or log off), applies the memory limit and ends the process when the
/// job closes. It inherits only the handles it is given (its pipe to the host). It may read and run the files of its
/// <see cref="SandboxStartInfo.ReadableFolders"/> (the program and the runtime) and write in its
/// <see cref="SandboxStartInfo.WritableFolders"/> (the frames' session folder): both get an entry for the AppContainer in
/// their ACL, the writable ones also the low integrity label. Dynamic code stays allowed (no mitigation policy against it),
/// because the .NET JIT and scripts compiled to IL need it. System fonts (C:\Windows\Fonts) are readable by every
/// AppContainer already.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class AppContainerSandbox : IProcessSandbox
{
    /// <summary>The name of the AppContainer profile all renderers share.</summary>
    public const string DefaultProfileName = "ManagedWebEngine.Renderer";

    private const int ErrorAlreadyExistsHResult = unchecked((int)0x800700B7);
    private const uint CreateSuspended = 0x4;
    private const uint CreateUnicodeEnvironment = 0x400;
    private const uint ExtendedStartupInfoPresent = 0x80000;
    private const uint CreateNoWindow = 0x08000000;
    private const nint ProcThreadAttributeHandleList = 0x20002;
    private const nint ProcThreadAttributeSecurityCapabilities = 0x20009;
    private const uint HandleFlagInherit = 0x1;
    private const int JobObjectBasicUiRestrictions = 4;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitActiveProcess = 0x8;
    private const uint JobObjectLimitProcessMemory = 0x100;
    private const uint JobObjectLimitDieOnUnhandledException = 0x400;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    // JOB_OBJECT_UILIMIT_HANDLES, READCLIPBOARD, WRITECLIPBOARD, SYSTEMPARAMETERS, DISPLAYSETTINGS, GLOBALATOMS, DESKTOP, EXITWINDOWS.
    private const uint JobObjectUiLimitAll = 0xFF;
    private const int SeFileObject = 1;
    private const uint LabelSecurityInformation = 0x10;
    // Low integrity, inherited by files and folders, no write up.
    private const string LowLabelSddl = "S:(ML;OICI;NW;;;LW)";

    private static readonly SecurityIdentifier AllApplicationPackages = new("S-1-15-2-1");

    private readonly byte[] _sid;

    /// <summary>
    /// Uses the AppContainer profile <paramref name="profileName"/> of the current user, created on first use (it has no
    /// capability). Throws <see cref="PlatformNotSupportedException"/> before Windows 10.
    /// </summary>
    public AppContainerSandbox(string profileName = DefaultProfileName)
    {
        ArgumentException.ThrowIfNullOrEmpty(profileName);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            throw new PlatformNotSupportedException("The AppContainer sandbox needs Windows 10 or later.");
        }

        var result = CreateAppContainerProfile(profileName, profileName, "The renderer processes of ManagedWebEngine.", 0, 0, out var sid);
        if (result == ErrorAlreadyExistsHResult)
        {
            result = DeriveAppContainerSidFromAppContainerName(profileName, out sid);
        }

        if (result != 0)
        {
            throw new IOException($"The AppContainer profile \"{profileName}\" could not be created (HRESULT 0x{result:X8}).");
        }

        try
        {
            var identifier = new SecurityIdentifier(sid);
            Identity = identifier;
            _sid = new byte[identifier.BinaryLength];
            identifier.GetBinaryForm(_sid, 0);
        }
        finally
        {
            FreeSid(sid);
        }

        ProfileName = profileName;
    }

    public string ProfileName { get; }

    /// <summary>The AppContainer's SID.</summary>
    public SecurityIdentifier Identity { get; }

    public string? ChannelIdentity => Identity.Value;

    public SandboxedProcess Start(SandboxStartInfo start)
    {
        ArgumentNullException.ThrowIfNull(start);
        foreach (var folder in start.ReadableFolders)
        {
            Grant(folder, FileSystemRights.ReadAndExecute, lowLabel: false);
        }

        foreach (var folder in start.WritableFolders)
        {
            Grant(folder, FileSystemRights.Modify | FileSystemRights.Synchronize, lowLabel: true);
        }

        var job = CreateJob(start.MemoryLimitBytes);
        try
        {
            return new SandboxedProcess(CreateConfined(start, job), job);
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    // Gives the AppContainer the rights on the folder and everything in it, unless it has them already (also inherited). A
    // readable folder that lets every AppContainer (ALL APPLICATION PACKAGES) read and run its files already (the runtime under
    // Program Files) is left as it is, and so is one whose ACL this user may not change.
    private void Grant(string folder, FileSystemRights rights, bool lowLabel)
    {
        var directory = new DirectoryInfo(folder);
        var security = directory.GetAccessControl(AccessControlSections.Access);
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        bool Has(SecurityIdentifier sid) => rules.Any(rule => rule.IdentityReference == sid
            && rule.AccessControlType == AccessControlType.Allow
            && (rule.FileSystemRights & rights) == rights
            && rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
        var granted = Has(Identity) || (!lowLabel && Has(AllApplicationPackages));
        if (!granted)
        {
            security.AddAccessRule(new FileSystemAccessRule(Identity, rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            try
            {
                directory.SetAccessControl(security);
            }
            catch (UnauthorizedAccessException) when (!lowLabel)
            {
                return;
            }
        }

        if (lowLabel)
        {
            SetLowLabel(directory.FullName);
        }
    }

    private static void SetLowLabel(string path)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(LowLabelSddl, 1, out var descriptor, 0))
        {
            throw new IOException($"The low integrity label could not be built (error {Marshal.GetLastPInvokeError()}).");
        }

        try
        {
            if (!GetSecurityDescriptorSacl(descriptor, out _, out var sacl, out _))
            {
                throw new IOException($"The low integrity label could not be read (error {Marshal.GetLastPInvokeError()}).");
            }

            var error = SetNamedSecurityInfoW(path, SeFileObject, LabelSecurityInformation, 0, 0, 0, sacl);
            if (error != 0)
            {
                throw new IOException($"The low integrity label could not be set on \"{path}\" (error {error}).");
            }
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    private static Job CreateJob(long? memoryLimitBytes)
    {
        var handle = CreateJobObjectW(0, 0);
        if (handle == 0)
        {
            throw new IOException($"The renderer's job object could not be created (error {Marshal.GetLastPInvokeError()}).");
        }

        var job = new Job(handle);
        var limits = new JobObjectExtendedLimit
        {
            LimitFlags = JobObjectLimitKillOnJobClose | JobObjectLimitActiveProcess | JobObjectLimitDieOnUnhandledException,
            ActiveProcessLimit = 1,
        };
        if (memoryLimitBytes is { } bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
            limits.LimitFlags |= JobObjectLimitProcessMemory;
            limits.ProcessMemoryLimit = (nuint)bytes;
        }

        var ui = new JobObjectUiRestrictions { UiRestrictionsClass = JobObjectUiLimitAll };
        if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, &limits, sizeof(JobObjectExtendedLimit))
            || !SetInformationJobObject(handle, JobObjectBasicUiRestrictions, &ui, sizeof(JobObjectUiRestrictions)))
        {
            var error = Marshal.GetLastPInvokeError();
            job.Dispose();
            throw new IOException($"The renderer's job object could not be limited (error {error}).");
        }

        return job;
    }

    // Makes the handles inheritable for the start only, then CreateProcess with the AppContainer's security capabilities and
    // the explicit handle list, suspended, so the process is in its job before it runs a single instruction.
    private int CreateConfined(SandboxStartInfo start, Job job)
    {
        var handles = start.InheritedHandles.ToArray();
        foreach (var handle in handles)
        {
            if (!SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit))
            {
                throw new IOException($"A handle for the renderer could not be made inheritable (error {Marshal.GetLastPInvokeError()}).");
            }
        }

        try
        {
            return CreateConfined(start, job, handles);
        }
        finally
        {
            // Inheritable only for this start: a process another thread starts later must not inherit the renderer's handles.
            foreach (var handle in handles)
            {
                SetHandleInformation(handle, HandleFlagInherit, 0);
            }
        }
    }

    private int CreateConfined(SandboxStartInfo start, Job job, nint[] handles)
    {
        var commandLine = new StringBuilder(Quote(start.FileName));
        foreach (var argument in start.Arguments)
        {
            commandLine.Append(' ').Append(Quote(argument));
        }

        var environment = new StringBuilder();
        foreach (var (name, value) in start.Environment.Where(e => e.Value is not null).OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            environment.Append(name).Append('=').Append(value).Append('\0');
        }

        environment.Append('\0');
        var commandChars = (commandLine.ToString() + '\0').ToCharArray();
        var environmentChars = environment.ToString().ToCharArray();

        var attributeCount = handles.Length > 0 ? 2 : 1;
        nint size = 0;
        InitializeProcThreadAttributeList(0, attributeCount, 0, ref size);
        var attributes = Marshal.AllocHGlobal(size);
        var initialized = false;
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, attributeCount, 0, ref size))
            {
                throw new IOException($"The renderer's start attributes could not be built (error {Marshal.GetLastPInvokeError()}).");
            }

            initialized = true;
            fixed (byte* sid = _sid)
            fixed (nint* handleList = handles)
            fixed (char* command = commandChars)
            fixed (char* environmentBlock = environmentChars)
            {
                var capabilities = new SecurityCapabilities { AppContainerSid = (nint)sid };
                if (!UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeSecurityCapabilities, &capabilities,
                        sizeof(SecurityCapabilities), 0, 0)
                    || (handles.Length > 0 && !UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeHandleList, handleList,
                        handles.Length * sizeof(nint), 0, 0)))
                {
                    throw new IOException($"The renderer's start attributes could not be set (error {Marshal.GetLastPInvokeError()}).");
                }

                var startup = new StartupInfoEx { AttributeList = attributes };
                startup.StartupInfo.Size = sizeof(StartupInfoEx);
                if (!CreateProcessW(start.FileName, command, 0, 0, handles.Length > 0,
                        CreateSuspended | CreateUnicodeEnvironment | ExtendedStartupInfoPresent | CreateNoWindow,
                        environmentBlock, start.WorkingDirectory, &startup, out var info))
                {
                    throw new IOException($"The renderer could not be started in its AppContainer (error {Marshal.GetLastPInvokeError()}).");
                }

                try
                {
                    if (!AssignProcessToJobObject(job.Handle, info.Process))
                    {
                        var error = Marshal.GetLastPInvokeError();
                        TerminateProcess(info.Process, 1);
                        throw new IOException($"The renderer could not be put into its job object (error {error}).");
                    }

                    if (ResumeThread(info.Thread) == uint.MaxValue)
                    {
                        var error = Marshal.GetLastPInvokeError();
                        TerminateProcess(info.Process, 1);
                        throw new IOException($"The renderer could not be resumed (error {error}).");
                    }

                    // The job keeps the process handle open from here on, so the id cannot be reused while the host watches it.
                    job.Process = info.Process;
                    info.Process = 0;
                    return info.ProcessId;
                }
                finally
                {
                    CloseHandle(info.Thread);
                    if (info.Process != 0)
                    {
                        CloseHandle(info.Process);
                    }
                }
            }
        }
        finally
        {
            if (initialized)
            {
                DeleteProcThreadAttributeList(attributes);
            }

            Marshal.FreeHGlobal(attributes);
        }
    }

    // The command line rules of CommandLineToArgvW: quotes around arguments with blanks or quotes, backslashes before a
    // quote doubled.
    private static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0)
        {
            return argument;
        }

        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }

        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }

    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CreateAppContainerProfile(string name, string displayName, string description, nint capabilities,
        uint capabilityCount, out nint sid);

    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);

    [LibraryImport("advapi32.dll")]
    private static partial nint FreeSid(nint sid);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out nint descriptor,
        nint size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSecurityDescriptorSacl(nint descriptor, [MarshalAs(UnmanagedType.Bool)] out bool present,
        out nint sacl, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint SetNamedSecurityInfoW(string name, int objectType, uint information, nint owner, nint group, nint dacl,
        nint sacl);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateJobObjectW(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int informationClass, void* information, int length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, void* value, nint size,
        nint previousValue, nint returnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string applicationName, char* commandLine, nint processAttributes,
        nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, char* environment,
        string? currentDirectory, StartupInfoEx* startupInfo, out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityCapabilities
    {
        public nint AppContainerSid;
        public nint Capabilities;
        public uint CapabilityCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectUiRestrictions
    {
        public uint UiRestrictionsClass;
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION: JOBOBJECT_BASIC_LIMIT_INFORMATION, IO_COUNTERS and the memory limits, flattened.
    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimit
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    /// <summary>The renderer's job and its process handle: closing the job ends the process (kill on close).</summary>
    private sealed class Job(nint handle) : IDisposable
    {
        private nint _handle = handle;
        private nint _process;

        public nint Handle => _handle;

        public nint Process
        {
            set => _process = value;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _handle, 0) is var handle and not 0)
            {
                CloseHandle(handle);
            }

            if (Interlocked.Exchange(ref _process, 0) is var process and not 0)
            {
                CloseHandle(process);
            }
        }
    }
}
