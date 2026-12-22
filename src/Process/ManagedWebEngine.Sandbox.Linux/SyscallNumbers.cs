namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// The numbers of the system calls the filter names, per architecture (x86-64: arch/x86/entry/syscalls/syscall_64.tbl; arm64:
/// include/uapi/asm-generic/unistd.h). A name missing for an architecture does not exist there (arm64 has only the *at calls).
/// </summary>
internal static class SyscallNumbers
{
    public static readonly Dictionary<string, int> X64 = new()
    {
        ["read"] = 0, ["write"] = 1, ["open"] = 2, ["close"] = 3, ["stat"] = 4, ["fstat"] = 5, ["lstat"] = 6, ["poll"] = 7,
        ["lseek"] = 8, ["mmap"] = 9, ["mprotect"] = 10, ["munmap"] = 11, ["brk"] = 12, ["rt_sigaction"] = 13,
        ["rt_sigprocmask"] = 14, ["rt_sigreturn"] = 15, ["ioctl"] = 16, ["pread64"] = 17, ["pwrite64"] = 18, ["readv"] = 19,
        ["writev"] = 20, ["access"] = 21, ["pipe"] = 22, ["select"] = 23, ["sched_yield"] = 24, ["mremap"] = 25, ["msync"] = 26,
        ["mincore"] = 27, ["madvise"] = 28, ["dup"] = 32, ["dup2"] = 33, ["nanosleep"] = 35, ["getpid"] = 39, ["sendfile"] = 40,
        ["socket"] = 41, ["connect"] = 42, ["accept"] = 43, ["sendto"] = 44, ["recvfrom"] = 45, ["sendmsg"] = 46,
        ["recvmsg"] = 47, ["shutdown"] = 48, ["bind"] = 49, ["listen"] = 50, ["getsockname"] = 51, ["getpeername"] = 52,
        ["socketpair"] = 53, ["setsockopt"] = 54, ["getsockopt"] = 55, ["clone"] = 56, ["fork"] = 57, ["vfork"] = 58,
        ["execve"] = 59, ["exit"] = 60, ["wait4"] = 61, ["kill"] = 62, ["uname"] = 63, ["fcntl"] = 72, ["flock"] = 73,
        ["fsync"] = 74, ["fdatasync"] = 75, ["ftruncate"] = 77, ["getcwd"] = 79, ["chdir"] = 80, ["fchdir"] = 81,
        ["rename"] = 82, ["mkdir"] = 83, ["rmdir"] = 84, ["unlink"] = 87, ["readlink"] = 89, ["fchmod"] = 91, ["umask"] = 95, ["gettimeofday"] = 96, ["getrlimit"] = 97,
        ["getrusage"] = 98, ["sysinfo"] = 99, ["times"] = 100, ["ptrace"] = 101, ["getuid"] = 102, ["getgid"] = 104,
        ["geteuid"] = 107, ["getegid"] = 108, ["getppid"] = 110, ["getpgrp"] = 111, ["getgroups"] = 115, ["getresuid"] = 118,
        ["getresgid"] = 120, ["getpgid"] = 121, ["getsid"] = 124, ["rt_sigtimedwait"] = 128, ["sigaltstack"] = 131,
        ["statfs"] = 137, ["fstatfs"] = 138, ["getpriority"] = 140, ["sched_getparam"] = 143, ["sched_getscheduler"] = 145,
        ["sched_get_priority_max"] = 146, ["sched_get_priority_min"] = 147, ["pivot_root"] = 155, ["prctl"] = 157,
        ["arch_prctl"] = 158, ["chroot"] = 161, ["mount"] = 165, ["umount2"] = 166, ["gettid"] = 186, ["tkill"] = 200,
        ["time"] = 201, ["futex"] = 202, ["sched_getaffinity"] = 204, ["epoll_create"] = 213, ["getdents64"] = 217,
        ["set_tid_address"] = 218, ["restart_syscall"] = 219, ["fadvise64"] = 221, ["clock_gettime"] = 228,
        ["clock_getres"] = 229, ["clock_nanosleep"] = 230, ["exit_group"] = 231, ["epoll_wait"] = 232, ["epoll_ctl"] = 233,
        ["tgkill"] = 234, ["get_mempolicy"] = 239, ["openat"] = 257, ["mkdirat"] = 258, ["newfstatat"] = 262,
        ["unlinkat"] = 263, ["renameat"] = 264, ["readlinkat"] = 267, ["faccessat"] = 269, ["pselect6"] = 270, ["ppoll"] = 271,
        ["unshare"] = 272, ["set_robust_list"] = 273, ["get_robust_list"] = 274, ["utimensat"] = 280, ["epoll_pwait"] = 281,
        ["fallocate"] = 285, ["accept4"] = 288, ["eventfd2"] = 290, ["epoll_create1"] = 291, ["dup3"] = 292, ["pipe2"] = 293,
        ["preadv"] = 295, ["pwritev"] = 296, ["recvmmsg"] = 299, ["prlimit64"] = 302, ["sendmmsg"] = 307, ["setns"] = 308,
        ["getcpu"] = 309, ["process_vm_readv"] = 310, ["process_vm_writev"] = 311, ["renameat2"] = 316, ["seccomp"] = 317,
        ["getrandom"] = 318, ["memfd_create"] = 319, ["bpf"] = 321, ["execveat"] = 322, ["membarrier"] = 324,
        ["copy_file_range"] = 326, ["statx"] = 332, ["rseq"] = 334, ["clone3"] = 435, ["close_range"] = 436,
        ["faccessat2"] = 439, ["epoll_pwait2"] = 441, ["landlock_create_ruleset"] = 444, ["landlock_add_rule"] = 445,
        ["landlock_restrict_self"] = 446, ["futex_waitv"] = 449,
    };

    public static readonly Dictionary<string, int> Arm64 = new()
    {
        ["getcwd"] = 17, ["eventfd2"] = 19, ["epoll_create1"] = 20, ["epoll_ctl"] = 21, ["epoll_pwait"] = 22, ["dup"] = 23,
        ["dup3"] = 24, ["fcntl"] = 25, ["ioctl"] = 29, ["flock"] = 32, ["mkdirat"] = 34, ["unlinkat"] = 35, ["renameat"] = 38,
        ["umount2"] = 39, ["mount"] = 40, ["pivot_root"] = 41, ["statfs"] = 43, ["fstatfs"] = 44, ["ftruncate"] = 46,
        ["fallocate"] = 47, ["faccessat"] = 48, ["chdir"] = 49, ["fchdir"] = 50, ["chroot"] = 51, ["fchmod"] = 52,
        ["openat"] = 56, ["close"] = 57, ["pipe2"] = 59, ["getdents64"] = 61, ["lseek"] = 62, ["read"] = 63, ["write"] = 64,
        ["readv"] = 65, ["writev"] = 66, ["pread64"] = 67, ["pwrite64"] = 68, ["preadv"] = 69, ["pwritev"] = 70,
        ["sendfile"] = 71, ["pselect6"] = 72, ["ppoll"] = 73, ["readlinkat"] = 78, ["newfstatat"] = 79, ["fstat"] = 80,
        ["fsync"] = 82, ["fdatasync"] = 83, ["utimensat"] = 88, ["exit"] = 93, ["exit_group"] = 94, ["set_tid_address"] = 96,
        ["unshare"] = 97, ["futex"] = 98, ["set_robust_list"] = 99, ["get_robust_list"] = 100, ["nanosleep"] = 101,
        ["clock_gettime"] = 113, ["clock_getres"] = 114, ["clock_nanosleep"] = 115, ["ptrace"] = 117,
        ["sched_getscheduler"] = 120, ["sched_getparam"] = 121, ["sched_getaffinity"] = 123, ["sched_yield"] = 124,
        ["sched_get_priority_max"] = 125, ["sched_get_priority_min"] = 126, ["restart_syscall"] = 128, ["kill"] = 129,
        ["tkill"] = 130, ["tgkill"] = 131, ["sigaltstack"] = 132, ["rt_sigaction"] = 134, ["rt_sigprocmask"] = 135,
        ["rt_sigtimedwait"] = 137, ["rt_sigreturn"] = 139, ["getpriority"] = 141, ["getresuid"] = 148, ["getresgid"] = 150,
        ["times"] = 153, ["getpgid"] = 155, ["getsid"] = 156, ["getgroups"] = 158, ["uname"] = 160, ["getrusage"] = 165,
        ["umask"] = 166, ["prctl"] = 167, ["getcpu"] = 168, ["gettimeofday"] = 169, ["getpid"] = 172, ["getppid"] = 173,
        ["getuid"] = 174, ["geteuid"] = 175, ["getgid"] = 176, ["getegid"] = 177, ["gettid"] = 178, ["sysinfo"] = 179,
        ["socket"] = 198, ["socketpair"] = 199, ["bind"] = 200, ["listen"] = 201, ["accept"] = 202, ["connect"] = 203,
        ["getsockname"] = 204, ["getpeername"] = 205, ["sendto"] = 206, ["recvfrom"] = 207, ["setsockopt"] = 208,
        ["getsockopt"] = 209, ["shutdown"] = 210, ["sendmsg"] = 211, ["recvmsg"] = 212, ["brk"] = 214, ["munmap"] = 215,
        ["mremap"] = 216, ["clone"] = 220, ["execve"] = 221, ["mmap"] = 222, ["fadvise64"] = 223, ["mprotect"] = 226,
        ["msync"] = 227, ["mincore"] = 232, ["madvise"] = 233, ["get_mempolicy"] = 236, ["accept4"] = 242, ["recvmmsg"] = 243,
        ["wait4"] = 260, ["prlimit64"] = 261, ["setns"] = 268, ["sendmmsg"] = 269, ["process_vm_readv"] = 270,
        ["process_vm_writev"] = 271, ["renameat2"] = 276, ["seccomp"] = 277, ["getrandom"] = 278, ["memfd_create"] = 279,
        ["bpf"] = 280, ["execveat"] = 281, ["membarrier"] = 283, ["copy_file_range"] = 285, ["statx"] = 291, ["rseq"] = 293,
        ["clone3"] = 435, ["close_range"] = 436, ["faccessat2"] = 439, ["epoll_pwait2"] = 441, ["landlock_create_ruleset"] = 444,
        ["landlock_add_rule"] = 445, ["landlock_restrict_self"] = 446, ["futex_waitv"] = 449,
    };
}
