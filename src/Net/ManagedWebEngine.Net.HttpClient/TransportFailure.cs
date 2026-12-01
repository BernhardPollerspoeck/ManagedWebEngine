namespace ManagedWebEngine.Net.HttpClient;

/// <summary>
/// The inner exception of a <see cref="NetException"/>: the original failure as text, so its details stay visible
/// without a System.Net exception type crossing the contract.
/// </summary>
internal sealed class TransportFailure(Exception original) : Exception(original.ToString());
