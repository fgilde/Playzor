#nullable disable
namespace Playzor.Core
{
    using Playzor.Compiler;
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using System.Xml.Linq;

    /// <summary>A source file in memory.</summary>
    public class CodeFile
    {
        /// <summary>Extension of razor files.</summary>
        public const string RazorFileExtension = ".razor";
        /// <summary>Extension of C# files.</summary>
        public const string CsharpFileExtension = ".cs";
        /// <summary>Extension of the file that lists the packages; it is not compiled.</summary>
        public const string RefFileExtension = ".ref";
        /// <summary>Name of the one text file without an extension, compared without case.</summary>
        public const string DockerfileName = "Dockerfile";

        /// <summary>Extensions of the text files that are edited but not compiled, compared without case.</summary>
        public static readonly IReadOnlySet<string> TextFileExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".json", ".css", ".js", ".md", ".txt", ".yml", ".yaml", ".html", ".svg", ".xml" };

        private CodeFileType? type;

        /// <summary>Path of the file, relative to the root folder.</summary>
        public string Path { get; init; }

        /// <summary>Text of the file.</summary>
        public string Content { get; set; }

        /// <summary>What the extension of <see cref="Path"/> says the file is.</summary>
        [JsonIgnore]
        public CodeFileType Type
        {
            get
            {
                if (!this.type.HasValue)
                {
                    var extension = System.IO.Path.GetExtension(this.Path);

                    this.type = extension switch
                    {
                        RazorFileExtension => CodeFileType.Razor,
                        CsharpFileExtension => CodeFileType.CSharp,
                        _ when TextFileExtensions.Contains(extension)
                               || string.Equals(System.IO.Path.GetFileName(this.Path), DockerfileName, StringComparison.OrdinalIgnoreCase) => CodeFileType.Text,
                        _ => CodeFileType.Hidden
                    };
                }

                return this.type.Value;
            }
        }

        /// <summary>A new file with the default content of its type.</summary>
        /// <param name="name">Path of the file.</param>
        public static CodeFile Create(string name)
        {
            var nameWithoutExtension = System.IO.Path.GetFileNameWithoutExtension(name);

            var newCodeFile = new CodeFile { Path = name };

            newCodeFile.Content = DefaultContent(newCodeFile, nameWithoutExtension);

            return newCodeFile;
        }

        private static string DefaultContent(CodeFile newCodeFile, string nameWithoutExtension)
        {
            if (newCodeFile.Type == CodeFileType.CSharp)
                return string.Format(CompilerDefaults.DefaultCSharpFileContentFormat, nameWithoutExtension);
            if (newCodeFile.Type == CodeFileType.Razor)
            {
                if (newCodeFile.Path == CompilerDefaults.ImportsFileName)
                    return CompilerDefaults.DefaultImports;
                return string.Format(CompilerDefaults.DefaultRazorFileContentFormat, nameWithoutExtension);
            }
            return string.Empty;
        }
    }
}
