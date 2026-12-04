using System.Reflection;
using Jint;
using Jint.Native;
using Jint.Native.Object;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// SharedArrayBuffers across realms (#1256): Jint keeps a SharedArrayBuffer's bytes in a managed array, and its type, its
/// constructor over given bytes and the bytes themselves are internal. Posting one to a worker needs a SharedArrayBuffer
/// of the worker's realm over the same array, so this reaches them by reflection, without changing Jint (the owner's
/// decision on #1256, also for the JS API's shared memories). A Jint update can break it: the lookups fail with an
/// InvalidOperationException naming the member when a SharedArrayBuffer is posted (ordinary ArrayBuffers are not affected), and the end-to-end test of a worker waiting on a posted buffer
/// (CrossOriginIsolationTests in Core.Tests) catches a change of behaviour. Atomics.wait/notify of different engines meet
/// on the same array, as Jint keeps its waiters per array for the whole process.
/// </summary>
internal static class JintSharedBuffers
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // Looked up on first use, not in a type initializer: a missing member then fails only the SharedArrayBuffer at hand,
    // with its own message, and ordinary ArrayBuffers keep working (IsShared is false without the type).
    private static readonly Type? SharedType = typeof(Engine).Assembly.GetType("Jint.Native.JsSharedArrayBuffer");

    // JsSharedArrayBuffer(Engine engine, byte[] data, uint? arrayBufferMaxByteLength, uint byteLength)
    private static readonly Lazy<ConstructorInfo?> Constructor = new(() =>
        SharedType?.GetConstructor(Members, [typeof(Engine), typeof(byte[]), typeof(uint?), typeof(uint)]));

    private static readonly Lazy<MethodInfo?> Data = new(() => typeof(JsArrayBuffer).GetProperty("ArrayBufferData", Members)?.GetMethod);

    public static bool IsShared(JsArrayBuffer buffer) => SharedType?.IsInstanceOfType(buffer) == true;

    /// <summary>The memory of a SharedArrayBuffer itself, not a copy.</summary>
    public static byte[] Bytes(JsArrayBuffer buffer) =>
        (byte[])(Data.Value ?? throw Missing("the property JsArrayBuffer.ArrayBufferData")).Invoke(buffer, null)!;

    /// <summary>A SharedArrayBuffer of <paramref name="engine"/> over <paramref name="data"/>; its prototype is still ArrayBuffer's.</summary>
    public static ObjectInstance Create(Engine engine, byte[] data) =>
        (ObjectInstance)(Constructor.Value ?? throw Missing("the constructor JsSharedArrayBuffer(Engine, byte[], uint?, uint)"))
            .Invoke([engine, data, null, (uint)data.Length]);

    private static InvalidOperationException Missing(string member) =>
        new($"This Jint version has no {member}; sharing SharedArrayBuffers between realms needs it (see JintSharedBuffers).");
}
