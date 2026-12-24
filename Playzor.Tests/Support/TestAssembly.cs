using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Playzor.Tests.Support;

/// <summary>Reads the metadata of a compiled assembly without loading it.</summary>
internal static class TestAssembly
{
    public static string Name(byte[] image)
    {
        using var pe = new PEReader(new MemoryStream(image));
        var reader = pe.GetMetadataReader();
        return reader.GetString(reader.GetAssemblyDefinition().Name);
    }

    /// <summary>Full names (Namespace.Type) of the types in the assembly.</summary>
    public static IReadOnlyList<string> TypeNames(byte[] image)
    {
        using var pe = new PEReader(new MemoryStream(image));
        var reader = pe.GetMetadataReader();
        return reader.TypeDefinitions
            .Select(handle => reader.GetTypeDefinition(handle))
            .Select(type => (Namespace: reader.GetString(type.Namespace), Name: reader.GetString(type.Name)))
            .Select(type => type.Namespace.Length == 0 ? type.Name : type.Namespace + "." + type.Name)
            .ToList();
    }

    /// <summary>Simple names of the assemblies it references.</summary>
    public static IReadOnlyList<string> ReferencedAssemblies(byte[] image)
    {
        using var pe = new PEReader(new MemoryStream(image));
        var reader = pe.GetMetadataReader();
        return reader.AssemblyReferences
            .Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name))
            .ToList();
    }
}
