using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The file input (#1273): its activation (a click, Enter or Space, a click on its label; a script's click() only with transient
/// activation, #1614) asks the host for files with <see cref="FilePickerRequested"/>; the host's <see cref="FilesChosen"/>
/// is read through the browsing context's file access into the input's <see cref="FormControlState.Files"/>, then
/// <c>input</c> and <c>change</c> fire. An empty answer cancels: <c>cancel</c> fires and the files stay.
/// </summary>
internal sealed partial class Page
{
    private long _lastFilePickerRequest;
    private (long RequestId, BrowsingContext Context, Element Input)? _filePicker;

    /// <summary>The activation behaviour of an input of type file: asks the host for files (one request per page at a time).</summary>
    private void RequestFiles(BrowsingContext context, Element input)
    {
        var accept = (input.GetAttribute("accept") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token.ToLowerInvariant())
            .Where(token => token.StartsWith('.') || token.Contains('/'))
            .Select(token => new FileAcceptToken(token))
            .ToArray();
        var request = ++_lastFilePickerRequest;
        _filePicker = (request, context, input);
        Publish(new FilePickerRequested(_id, request, accept, input.HasAttribute("multiple"), input.HasAttribute("webkitdirectory")));
    }

    /// <summary>The host's answer to the last <see cref="FilePickerRequested"/>; an answer to an older request is ignored.</summary>
    public void FilesChosen(FilesChosen answer)
    {
        if (_filePicker is not { } picker || picker.RequestId != answer.RequestId)
        {
            return;
        }

        _filePicker = null;
        if (!picker.Input.IsConnected || picker.Context.Document != picker.Input.NodeDocument)
        {
            return;
        }

        if (answer.Paths.Length == 0)
        {
            picker.Input.DispatchEvent(new Event("cancel") { Bubbles = true, IsTrusted = true });
            RunMicrotasks();
            return;
        }

        _ = ReadChosenFilesAsync(picker.Context, picker.Input, answer.Paths);
    }

    private async Task ReadChosenFilesAsync(BrowsingContext context, Element input, ChosenFile[] chosen)
    {
        var files = new List<SelectedFile>();
        foreach (var file in chosen)
        {
            var read = await context.ReadChosenFileAsync(file.Path);
            if (read is not { } bytes)
            {
                context.Scripts?.Log(ConsoleLevel.Error, $"The chosen file \"{file.Path}\" cannot be read.", input.NodeDocument.Url.Href);
                continue;
            }

            files.Add(new SelectedFile(Path.GetFileName(file.Path), FileMimeType(file.Path), bytes.LastModified, bytes.Body,
                file.RelativePath));
        }

        if (!input.IsConnected || files.Count == 0)
        {
            return;
        }

        input.GetOrCreateFormState(string.Empty).Files = files;
        UserChanged(input);
        input.DispatchEvent(new Event("input") { Bubbles = true, Composed = true, IsTrusted = true });
        input.DispatchEvent(new Event("change") { Bubbles = true, IsTrusted = true });
        RunMicrotasks();
        _needsFrame = true;
    }

    /// <summary>The MIME type of a chosen file from its extension (File API: the type a user agent knows), empty when unknown.</summary>
    internal static string FileMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".txt" or ".text" => "text/plain",
        ".html" or ".htm" => "text/html",
        ".css" => "text/css",
        ".csv" => "text/csv",
        ".js" or ".mjs" => "text/javascript",
        ".json" => "application/json",
        ".xml" => "text/xml",
        ".md" => "text/markdown",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".gz" => "application/gzip",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".svg" => "image/svg+xml",
        ".avif" => "image/avif",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".wasm" => "application/wasm",
        _ => string.Empty,
    };
}
