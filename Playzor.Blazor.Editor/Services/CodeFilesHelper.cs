namespace Playzor.Blazor.Editor.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using Playzor.Blazor.Editor.Components;
    using Playzor.Core;
    using Microsoft.AspNetCore.WebUtilities;

    public static class CodeFilesHelper
    {
        private const int MainComponentFileContentMinLength = 10;

        public static readonly HashSet<string> ValidCodeFileExtensions = new(StringComparer.Ordinal)
        {
            CodeFile.RazorFileExtension,
            CodeFile.CsharpFileExtension,
            CodeFile.RefFileExtension
        };

        /// <summary>
        /// Extensions the upload dialog lets through, without the dot. The empty one is there for the
        /// Dockerfile; <see cref="IsUploadable"/> sorts out the other files without an extension.
        /// </summary>
        public static IReadOnlyList<string> UploadExtensions { get; } = new[] { "zip", "rar", "" }
            .Concat(ValidCodeFileExtensions.Concat(CodeFile.TextFileExtensions).Select(e => e.TrimStart('.')))
            .ToArray();

        /// <summary>Whether an uploaded file is taken over.</summary>
        public static bool IsUploadable(string fileName)
        {
            var name = (fileName ?? string.Empty).Replace('\\', '/').Split('/')[^1];
            var extension = Path.GetExtension(name).TrimStart('.');
            return extension.Length == 0
                ? name.Equals(CodeFile.DockerfileName, StringComparison.OrdinalIgnoreCase)
                : UploadExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Monaco language id for a path.</summary>
        public static string GetEditorLanguage(string path)
        {
            if (string.Equals(Path.GetFileName(path), CodeFile.DockerfileName, StringComparison.OrdinalIgnoreCase))
                return "dockerfile";

            return Path.GetExtension(path)?.ToLowerInvariant() switch
            {
                CodeFile.RazorFileExtension => "razor",
                CodeFile.CsharpFileExtension => "csharp",
                ".json" or CodeFile.RefFileExtension => "json",
                ".css" => "css",
                ".js" => "javascript",
                ".md" => "markdown",
                ".yml" or ".yaml" => "yaml",
                ".html" => "html",
                ".svg" or ".xml" => "xml",
                _ => "plaintext"
            };
        }

        /// <summary>
        /// Whether two texts of a file are the same to the editor. A byte order mark, "\r\n" against "\n" and, in a
        /// razor file, the line break between "@code" and its brace make no difference: the editor rewrites them on
        /// its own. Null equals empty.
        /// </summary>
        /// <param name="path">Path of the file; its extension says whether it is a razor file.</param>
        /// <param name="left">One text.</param>
        /// <param name="right">The other text.</param>
        public static bool IsSameText(string path, string left, string right) => ShownText(path, left) == ShownText(path, right);

        /// <summary>
        /// The text without what the editor rewrites: monaco drops the byte order mark and unifies the line ends,
        /// <see cref="CodeEditor"/> joins "@code" with its brace.
        /// </summary>
        private static string ShownText(string path, string content)
            => CodeEditor.TextToShow(new CodeFile { Path = path, Content = content }).TrimStart('\uFEFF').Replace("\r\n", "\n");

        private static bool IsTextFile(string path) => new CodeFile { Path = path }.Type == CodeFileType.Text;

        /// <summary>Text files need no identifiers: letters, digits, '.', '_' and '-' in every segment.</summary>
        private static string TextFilePathError(IEnumerable<string> segments)
        {
            foreach (var segment in segments)
            {
                if (segment.Length == 0)
                    return "Path cannot contain empty segments or start with '/'.";

                if (segment is "." or ".." || !segment.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
                    return $"'{segment}' is not a valid name. Only letters, digits, '.', '_' and '-' are allowed.";
            }

            return null;
        }

        // not SyntaxFacts: a host that compiles on its server can then leave the roslyn assemblies unloaded
        private static bool IsIdentifier(string name) =>
            name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_');

        /// <summary>
        /// Normalizes a code file path. Supports relative folder paths ("Components/Header.razor"):
        /// every folder segment of a code file must be a valid C# identifier, the file part follows the classic rules.
        /// Text files may use letters, digits, '.', '_' and '-' and keep their name.
        /// </summary>
        public static string NormalizeCodeFilePath(string path, out string error)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Path cannot be empty.";
                return null;
            }

            var trimmedPath = path.Trim().Replace('\\', '/');

            var segments = trimmedPath.Split('/');
            if (IsTextFile(segments[^1].Trim()))
            {
                var textSegments = segments.Select(s => s.Trim()).ToArray();
                error = TextFilePathError(textSegments);
                return error == null ? string.Join("/", textSegments) : null;
            }

            var folderSegments = new List<string>();
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var segment = segments[i].Trim();
                if (segment.Length == 0)
                {
                    error = "Path cannot contain empty segments or start with '/'.";
                    return null;
                }

                if (!IsIdentifier(segment))
                {
                    error = $"'{segment}' is not a valid folder name. It must be a valid C# identifier.";
                    return null;
                }

                folderSegments.Add(segment);
            }

            var filePart = segments[^1].Trim();

            var extension = Path.GetExtension(filePart).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension))
            {
                // Razor files are the default
                extension = CodeFile.RazorFileExtension;
            }

            if (!ValidCodeFileExtensions.Contains(extension))
            {
                error = $"Extension cannot be '{extension}'. Valid extensions: {string.Join("; ", ValidCodeFileExtensions.Concat(CodeFile.TextFileExtensions))}";
                return null;
            }

            var fileName = Path.GetFileNameWithoutExtension(filePart);
            if (!IsIdentifier(fileName))
            {
                error = $"'{fileName}' is not a valid file name. It must be a valid C# identifier.";
                return null;
            }

            if (extension == CodeFile.RazorFileExtension && char.IsLower(fileName[0]))
            {
                error = $"'{fileName}' starts with a lowercase character. Razor file names must start with an uppercase character or _.";
                return null;
            }

            error = null;
            var normalizedFile = fileName + extension;
            return folderSegments.Count == 0 ? normalizedFile : string.Join("/", folderSegments) + "/" + normalizedFile;
        }

        public static string ValidateCodeFilesForSnippetCreation(IEnumerable<CodeFile> codeFiles)
        {
            if (codeFiles == null)
            {
                throw new ArgumentNullException(nameof(codeFiles));
            }

            var containsMainComponent = false;
            var processedFilePaths = new HashSet<string>();
            var index = 0;
            foreach (var codeFile in codeFiles)
            {
                if (codeFile == null)
                {
                    return $"File #{index} - no file.";
                }

                if (string.IsNullOrWhiteSpace(codeFile.Path))
                {
                    return $"File #{index} - no file path.";
                }

                if (processedFilePaths.Contains(codeFile.Path))
                {
                    return $"File '{codeFile.Path}' is duplicated.";
                }

                if (IsTextFile(codeFile.Path))
                {
                    var pathError = TextFilePathError(codeFile.Path.Split('/'));
                    if (pathError != null)
                    {
                        return $"File '{codeFile.Path}': {pathError}";
                    }
                }
                else
                {
                    var extension = Path.GetExtension(codeFile.Path);
                    if (!ValidCodeFileExtensions.Contains(extension))
                    {
                        return $"File '{codeFile.Path}' has invalid extension: {extension}. Valid extensions: {string.Join("; ", ValidCodeFileExtensions)}";
                    }

                    var fileName = Path.GetFileNameWithoutExtension(codeFile.Path);
                    if (!IsIdentifier(fileName))
                    {
                        return $"'{fileName}' is not a valid file name. It must be a valid C# identifier.";
                    }

                    if (extension == CodeFile.RazorFileExtension && char.IsLower(fileName[0]))
                    {
                        return $"'{fileName}' starts with a lowercase character. Razor file names must start with an uppercase character or _.";
                    }
                }

                if (codeFile.Path == CoreConstants.MainComponentFilePath)
                {
                    if (string.IsNullOrWhiteSpace(codeFile.Content) || codeFile.Content.Trim().Length < MainComponentFileContentMinLength)
                    {
                        return $"Main component content should be at least {MainComponentFileContentMinLength} characters long.";
                    }

                    if (codeFile.Content.Contains("@typeparam ", StringComparison.InvariantCultureIgnoreCase))
                    {
                        return "Main.razor component should not contain @typeparam directive. Create components requiring '@typeparam' directive in separate files.";
                    }

                    containsMainComponent = true;
                }

                processedFilePaths.Add(codeFile.Path);
                index++;
            }

            if (!containsMainComponent)
            {
                return "No main component file provided.";
            }

            return null;
        }

        public static IEnumerable<CodeFile> ToCodeFiles(this string urlEncodedBase64compressedCode)
            => InlineCode.Decode(urlEncodedBase64compressedCode);

        /// <summary>Packs the given files into a zip archive, one entry per file path.</summary>
        public static MemoryStream ToZipArchive(this IEnumerable<CodeFile> codeFiles)
        {
            var memoryStream = new MemoryStream();
            using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
            {
                foreach (var codeFile in codeFiles)
                {
                    var entry = archive.CreateEntry(codeFile.Path);
                    using var entryStream = entry.Open();
                    entryStream.Write(Encoding.UTF8.GetBytes(codeFile.Content ?? string.Empty));
                }
            }

            memoryStream.Position = 0;
            return memoryStream;
        }

        /// <summary>Reads every entry of a zip archive as a code file.</summary>
        public static async Task<IEnumerable<CodeFile>> FromZipArchiveAsync(Stream zipStream)
        {
            var result = new List<CodeFile>();

            using var zipArchive = new ZipArchive(zipStream, ZipArchiveMode.Read);
            foreach (var entry in zipArchive.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                result.Add(new CodeFile { Path = entry.FullName, Content = await reader.ReadToEndAsync() });
            }

            return result;
        }
    }
}
