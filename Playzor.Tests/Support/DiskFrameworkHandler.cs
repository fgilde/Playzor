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

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        lock (Requests)
            Requests.Add(uri);

        if (Fail)
            throw new HttpRequestException("DiskFrameworkHandler.Fail is set");

        var file = Path.GetFileName(uri.AbsolutePath);
        var name = Path.GetFileNameWithoutExtension(file);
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
