namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The names and legacy codes of DOMException (WebIDL 2.8.1, "DOMException names"), shared by the bindings of both engines:
/// the <c>code</c> of an exception by its name, and the constants (<c>INDEX_SIZE_ERR</c> ...) of the interface and its prototype.
/// </summary>
public static class DomExceptionNames
{
    /// <summary>The names that have a legacy code, with that code; every other name has the code 0.</summary>
    public static IReadOnlyList<KeyValuePair<string, int>> Codes { get; } =
    [
        new("IndexSizeError", 1), new("HierarchyRequestError", 3), new("WrongDocumentError", 4), new("InvalidCharacterError", 5),
        new("NoModificationAllowedError", 7), new("InUseAttributeError", 10), new("NotFoundError", 8), new("NotSupportedError", 9), new("InvalidStateError", 11),
        new("SyntaxError", 12), new("InvalidModificationError", 13), new("NamespaceError", 14), new("InvalidAccessError", 15),
        new("TypeMismatchError", 17), new("SecurityError", 18), new("NetworkError", 19), new("AbortError", 20),
        new("URLMismatchError", 21), new("QuotaExceededError", 22), new("TimeoutError", 23), new("InvalidNodeTypeError", 24),
        new("DataCloneError", 25),
    ];

    /// <summary>The constants of the interface object and the prototype, in the order of the standard.</summary>
    public static IReadOnlyList<KeyValuePair<string, int>> Constants { get; } =
    [
        new("INDEX_SIZE_ERR", 1), new("DOMSTRING_SIZE_ERR", 2), new("HIERARCHY_REQUEST_ERR", 3), new("WRONG_DOCUMENT_ERR", 4),
        new("INVALID_CHARACTER_ERR", 5), new("NO_DATA_ALLOWED_ERR", 6), new("NO_MODIFICATION_ALLOWED_ERR", 7), new("NOT_FOUND_ERR", 8),
        new("NOT_SUPPORTED_ERR", 9), new("INUSE_ATTRIBUTE_ERR", 10), new("INVALID_STATE_ERR", 11), new("SYNTAX_ERR", 12),
        new("INVALID_MODIFICATION_ERR", 13), new("NAMESPACE_ERR", 14), new("INVALID_ACCESS_ERR", 15), new("VALIDATION_ERR", 16),
        new("TYPE_MISMATCH_ERR", 17), new("SECURITY_ERR", 18), new("NETWORK_ERR", 19), new("ABORT_ERR", 20), new("URL_MISMATCH_ERR", 21),
        new("QUOTA_EXCEEDED_ERR", 22), new("TIMEOUT_ERR", 23), new("INVALID_NODE_TYPE_ERR", 24), new("DATA_CLONE_ERR", 25),
    ];

    /// <summary>The legacy code of <paramref name="name"/>; 0 for a name without one.</summary>
    public static int CodeOf(string name)
    {
        foreach (var (known, code) in Codes)
        {
            if (string.Equals(known, name, StringComparison.Ordinal))
            {
                return code;
            }
        }

        return 0;
    }
}
