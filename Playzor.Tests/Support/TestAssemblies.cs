using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Playzor.Tests.Support;

/// <summary>Managed assemblies of the test run by name (file name without .dll).</summary>
internal static class TestAssemblies
{
    public static readonly IReadOnlyDictionary<string, string> ByName = Find();

    private static IReadOnlyDictionary<string, string> Find()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        foreach (var path in trusted.Concat(Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Where(IsManaged)))
            result.TryAdd(Path.GetFileNameWithoutExtension(path), path);

        return result;
    }

    private static bool IsManaged(string path)
    {
        try
        {
            AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}
