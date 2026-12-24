using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Playzor.Tests.Support;

/// <summary>Serves _framework/{name}.dll from the assemblies on disk.</summary>
internal sealed class DiskFrameworkHandler : HttpMessageHandler
{
    public List<Uri> Requests { get; } = new();

    /// <summary>Assembly names answered with 404.</summary>
    public HashSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Fail { get; set; }

    /// <summary>Answers every request with this status instead of the file.</summary>
    public HttpStatusCode? Status { get; set; }

    /// <summary>Assembly names answered with bytes that are no assembly; each one once.</summary>
    public HashSet<string> CorruptOnce { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Assembly names answered with these bytes instead of the file.</summary>
    public Dictionary<string, byte[]> Answers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>No request is answered before this is completed.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        lock (Requests)
            Requests.Add(uri);

        if (Fail)
            throw new HttpRequestException("DiskFrameworkHandler.Fail is set");

        await Gate;
        if (Status is { } status)
            return new HttpResponseMessage(status);

        var file = Path.GetFileName(uri.AbsolutePath);
        var name = Path.GetFileNameWithoutExtension(file);
        if (Answers.TryGetValue(name, out var bytes))
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

        bool corrupt;
        lock (CorruptOnce)
            corrupt = CorruptOnce.Remove(name);
        if (corrupt)
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") };

        if (uri.AbsolutePath.EndsWith("/_framework/" + file, StringComparison.Ordinal)
            && file.EndsWith(".dll", StringComparison.Ordinal)
            && !Missing.Contains(name)
            && TestAssemblies.ByName.TryGetValue(name, out var path))
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(await File.ReadAllBytesAsync(path, cancellationToken))
            };
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
