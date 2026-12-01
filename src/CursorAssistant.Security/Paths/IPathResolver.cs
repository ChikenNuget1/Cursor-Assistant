using System.Diagnostics.CodeAnalysis;

namespace CursorAssistant.Security.Paths;

/// <summary>Turns a fully qualified path into the one real location it refers to.</summary>
public interface IPathResolver
{
    /// <summary>
    /// Resolves <paramref name="fullyQualifiedPath"/> so that two spellings of the same location
    /// produce the same result: collapses <c>.</c>/<c>..</c>, strips trailing dots and spaces, expands
    /// 8.3 short names, and follows junctions and symbolic links in every existing ancestor. The path
    /// itself need not exist.
    /// </summary>
    bool TryCanonicalize(
        string fullyQualifiedPath,
        [NotNullWhen(true)] out string? canonicalPath,
        [NotNullWhen(false)] out string? error);
}
